using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace ZapretGUI.Services;

/// <summary>
/// Service responsible for extracting and validating embedded runtime payloads (zapret and tgproxy)
/// to %ProgramData%\ZapretDesktop\runtime\ (or %LocalAppData% if non-admin) on startup.
/// </summary>
public static class PayloadExtractor
{
    private static readonly object _extractLock = new();

    public static string? LastError { get; private set; }

    public static string RuntimeRoot
    {
        get
        {
            if (ProcessOwnershipHelper.IsCurrentUserAdministrator())
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "ZapretDesktop",
                    "runtime");
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ZapretDesktop",
                "runtime");
        }
    }

    public static string ZapretRuntimePath => Path.Combine(RuntimeRoot, "zapret");
    public static string TgProxyRuntimePath => Path.Combine(RuntimeRoot, "tgproxy");

    public static void EnsureExtracted()
    {
        lock (_extractLock)
        {
            LastError = null;
            try
            {
                EnsureDirectoryWithPermissions(RuntimeRoot);
                TryMigrateFromLocalAppData();
                CleanStagingDirectories();
            }
            catch (Exception ex)
            {
                LastError = $"Ошибка инициализации папки runtime: {ex.Message}";
                Debug.WriteLine($"[PayloadExtractor] {LastError}");
                return;
            }

            var assembly = Assembly.GetExecutingAssembly();
            ExtractResource(assembly, "zapret", "payload.zapret.zip", ZapretRuntimePath, new[]
            {
                "bin/winws.exe", "bin/WinDivert.dll", "bin/WinDivert64.sys"
            });

            ExtractResource(assembly, "tgproxy", "payload.tgproxy.zip", TgProxyRuntimePath, new[]
            {
                "tg_ws_proxy.exe"
            });
        }
    }

    public static bool RepairPayload(string name, string logicalName, string targetDir)
    {
        lock (_extractLock)
        {
            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                ExtractResource(assembly, name, logicalName, targetDir, null, forceReextract: true);
                return true;
            }
            catch (Exception ex)
            {
                LastError = $"Не удалось восстановить {name}: {ex.Message}";
                return false;
            }
        }
    }

    public static bool VerifyFileAgainstPayload(string fullPath, string logicalZipName, string relativeEntryPath, out string? error)
    {
        error = null;
        if (!File.Exists(fullPath))
        {
            error = $"Файл не найден: {Path.GetFileName(fullPath)}";
            return false;
        }

        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            using var resourceStream = assembly.GetManifestResourceStream(logicalZipName);
            if (resourceStream == null)
            {
                error = $"Встроенный ресурс {logicalZipName} не найден в сборке.";
                return false;
            }

            using var archive = new ZipArchive(resourceStream, ZipArchiveMode.Read);
            string normRelative = relativeEntryPath.Replace('\\', '/').TrimStart('/');
            var entry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), normRelative, StringComparison.OrdinalIgnoreCase));

            if (entry == null)
            {
                error = $"Запись '{relativeEntryPath}' не найдена в архиве {logicalZipName}.";
                return false;
            }

            string expectedHash;
            using (var entryStream = entry.Open())
            using (var sha = SHA256.Create())
            {
                expectedHash = Convert.ToHexString(sha.ComputeHash(entryStream)).ToLowerInvariant();
            }

            string actualHash;
            using (var fileStream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sha = SHA256.Create())
            {
                actualHash = Convert.ToHexString(sha.ComputeHash(fileStream)).ToLowerInvariant();
            }

            if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Хэш SHA-256 файла {Path.GetFileName(fullPath)} не совпадает с оригиналом.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = $"Ошибка проверки файла {Path.GetFileName(fullPath)}: {ex.Message}";
            return false;
        }
    }

    private static void ExtractResource(
        Assembly assembly,
        string name,
        string logicalName,
        string targetDir,
        string[]? criticalFiles,
        bool forceReextract = false)
    {
        try
        {
            using Stream? resourceStream = assembly.GetManifestResourceStream(logicalName);
            if (resourceStream == null)
            {
                LastError = $"Встроенный ресурс '{logicalName}' не найден.";
                return;
            }

            string currentHash;
            using (var sha = SHA256.Create())
            {
                byte[] hashBytes = sha.ComputeHash(resourceStream);
                currentHash = Convert.ToHexString(hashBytes).ToLowerInvariant();
            }
            resourceStream.Position = 0;

            string hashFile = Path.Combine(targetDir, ".payload_hash");
            bool hashMatches = false;

            if (!forceReextract && Directory.Exists(targetDir) && File.Exists(hashFile))
            {
                try
                {
                    string existingHash = File.ReadAllText(hashFile).Trim();
                    if (string.Equals(existingHash, currentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        hashMatches = true;
                    }
                }
                catch { }
            }

            if (hashMatches && criticalFiles != null)
            {
                bool allCriticalOk = true;
                foreach (var cf in criticalFiles)
                {
                    string fullPath = Path.Combine(targetDir, cf.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(fullPath))
                    {
                        allCriticalOk = false;
                        break;
                    }
                }

                if (allCriticalOk)
                {
                    return;
                }
            }

            string stagingDir = Path.Combine(RuntimeRoot, $".staging_{name}_{Guid.NewGuid():N}");
            EnsureDirectoryWithPermissions(stagingDir);

            using (var archive = new ZipArchive(resourceStream, ZipArchiveMode.Read))
            {
                string stagingCanonical = Path.GetFullPath(stagingDir) + Path.DirectorySeparatorChar;

                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name) || entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                    {
                        string dirPath = Path.Combine(stagingDir, entry.FullName);
                        EnsureDirectoryWithPermissions(dirPath);
                        continue;
                    }

                    string destPath = Path.GetFullPath(Path.Combine(stagingDir, entry.FullName));
                    if (!destPath.StartsWith(stagingCanonical, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Попытка ZipSlip в записи: {entry.FullName}");
                    }

                    string? parentDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parentDir))
                    {
                        EnsureDirectoryWithPermissions(parentDir);
                    }

                    entry.ExtractToFile(destPath, overwrite: true);
                }
            }

            if (Directory.Exists(targetDir))
            {
                MigrateUserData(targetDir, stagingDir);
            }

            File.WriteAllText(Path.Combine(stagingDir, ".payload_hash"), currentHash);

            string oldDir = Path.Combine(RuntimeRoot, $".old_{name}_{Guid.NewGuid():N}");
            bool atomicSwapSucceeded = false;

            try
            {
                if (Directory.Exists(targetDir))
                {
                    Directory.Move(targetDir, oldDir);
                }
                Directory.Move(stagingDir, targetDir);
                atomicSwapSucceeded = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PayloadExtractor] Atomic move failed, falling back to in-place copy: {ex.Message}");
            }

            if (atomicSwapSucceeded)
            {
                try { if (Directory.Exists(oldDir)) Directory.Delete(oldDir, recursive: true); } catch { }
            }
            else
            {
                // In-place copy fallback if files were locked
                CopyDirectoryTree(stagingDir, targetDir, overwrite: true);
                try { Directory.Delete(stagingDir, recursive: true); } catch { }
            }
        }
        catch (Exception ex)
        {
            LastError = $"Ошибка распаковки {name}: {ex.Message}";
            Debug.WriteLine($"[PayloadExtractor] {LastError}");
        }
    }

    private static void MigrateUserData(string sourceDir, string targetDir)
    {
        try
        {
            string srcLists = Path.Combine(sourceDir, "lists");
            string dstLists = Path.Combine(targetDir, "lists");
            if (Directory.Exists(srcLists))
            {
                EnsureDirectoryWithPermissions(dstLists);

                // Preserve all *-user.txt
                foreach (var file in Directory.GetFiles(srcLists, "*-user.txt"))
                {
                    string fileName = Path.GetFileName(file);
                    string dest = Path.Combine(dstLists, fileName);
                    File.Copy(file, dest, overwrite: true);
                }

                // If user had customized ipset-all.txt with a backup
                string ipsetBackup = Path.Combine(srcLists, "ipset-all.txt.backup");
                if (File.Exists(ipsetBackup))
                {
                    File.Copy(ipsetBackup, Path.Combine(dstLists, "ipset-all.txt.backup"), overwrite: true);
                    string activeIpset = Path.Combine(srcLists, "ipset-all.txt");
                    if (File.Exists(activeIpset))
                    {
                        File.Copy(activeIpset, Path.Combine(dstLists, "ipset-all.txt"), overwrite: true);
                    }
                }
            }

            // Preserve utils/*.enabled flags
            string srcUtils = Path.Combine(sourceDir, "utils");
            string dstUtils = Path.Combine(targetDir, "utils");
            if (Directory.Exists(srcUtils))
            {
                EnsureDirectoryWithPermissions(dstUtils);
                foreach (var file in Directory.GetFiles(srcUtils, "*.enabled"))
                {
                    File.Copy(file, Path.Combine(dstUtils, Path.GetFileName(file)), overwrite: true);
                }
            }

            // Preserve active bin flags
            string srcBin = Path.Combine(sourceDir, "bin");
            string dstBin = Path.Combine(targetDir, "bin");
            if (Directory.Exists(srcBin))
            {
                EnsureDirectoryWithPermissions(dstBin);
                foreach (var file in Directory.GetFiles(srcBin, "ACTIVE_*.bin"))
                {
                    File.Copy(file, Path.Combine(dstBin, Path.GetFileName(file)), overwrite: true);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PayloadExtractor] MigrateUserData warning: {ex.Message}");
        }
    }

    private static void CopyDirectoryTree(string source, string target, bool overwrite)
    {
        EnsureDirectoryWithPermissions(target);
        foreach (var file in Directory.GetFiles(source))
        {
            string dest = Path.Combine(target, Path.GetFileName(file));
            try { File.Copy(file, dest, overwrite); } catch { }
        }
        foreach (var sub in Directory.GetDirectories(source))
        {
            string subDest = Path.Combine(target, Path.GetFileName(sub));
            CopyDirectoryTree(sub, subDest, overwrite);
        }
    }

    private static void TryMigrateFromLocalAppData()
    {
        try
        {
            if (!ProcessOwnershipHelper.IsCurrentUserAdministrator()) return;

            string localAppDataRuntime = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ZapretDesktop",
                "runtime");

            string localZapret = Path.Combine(localAppDataRuntime, "zapret");
            if (Directory.Exists(localZapret) && !Directory.Exists(ZapretRuntimePath))
            {
                EnsureDirectoryWithPermissions(ZapretRuntimePath);
                MigrateUserData(localZapret, ZapretRuntimePath);
            }
        }
        catch { }
    }

    private static void CleanStagingDirectories()
    {
        try
        {
            if (!Directory.Exists(RuntimeRoot)) return;
            foreach (var dir in Directory.GetDirectories(RuntimeRoot, ".*"))
            {
                string name = Path.GetFileName(dir);
                if (name.StartsWith(".staging_", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith(".old_", StringComparison.OrdinalIgnoreCase))
                {
                    try { Directory.Delete(dir, recursive: true); } catch { }
                }
            }
        }
        catch { }
    }

    private static void EnsureDirectoryWithPermissions(string path)
    {
        if (!Directory.Exists(path))
            Directory.CreateDirectory(path);

        if (OperatingSystem.IsWindows() && ProcessOwnershipHelper.IsCurrentUserAdministrator())
        {
            try
            {
                var dirInfo = new DirectoryInfo(path);
                var ds = dirInfo.GetAccessControl();
                ds.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

                var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

                var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                ds.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                ds.AddAccessRule(new FileSystemAccessRule(adminSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                ds.AddAccessRule(new FileSystemAccessRule(usersSid, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));

                dirInfo.SetAccessControl(ds);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PayloadExtractor] Failed setting ACL on {path}: {ex.Message}");
            }
        }
    }
}
