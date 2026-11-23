using System;
using System.IO;
using System.Threading.Tasks;

namespace ZapretGUI.Services;

public class ListManager
{
    private readonly ZapretManager _zapretManager;

    public string? LastError { get; private set; }

    public ListManager(ZapretManager zapretManager)
    {
        _zapretManager = zapretManager;
    }

    private string ResolveSafeListPath(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            LastError = "Имя файла не может быть пустым.";
            throw new ArgumentException("Имя файла не может быть пустым.", nameof(fileName));
        }

        if (Path.GetFileName(fileName) != fileName)
        {
            LastError = $"Недопустимое имя файла: {fileName}";
            throw new ArgumentException($"Недопустимое имя файла: {fileName}", nameof(fileName));
        }

        string listsRoot = Path.GetFullPath(_zapretManager.ListsPath);
        string expectedPrefix = listsRoot.EndsWith(Path.DirectorySeparatorChar)
            ? listsRoot
            : listsRoot + Path.DirectorySeparatorChar;

        string fullPath = Path.GetFullPath(Path.Combine(_zapretManager.ListsPath, fileName));
        if (!fullPath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            LastError = $"Попытка выхода за пределы каталога списков: {fileName}";
            throw new ArgumentException($"Попытка выхода за пределы каталога списков: {fileName}", nameof(fileName));
        }

        return fullPath;
    }

    public string GetListContent(string fileName)
    {
        LastError = null;
        try
        {
            string fullPath = ResolveSafeListPath(fileName);
            if (File.Exists(fullPath))
            {
                return File.ReadAllText(fullPath);
            }
        }
        catch (Exception ex)
        {
            LastError = $"Ошибка чтения файла '{fileName}': {ex.Message}";
        }
        return string.Empty;
    }

    public bool SaveListContent(string fileName, string content)
    {
        LastError = null;
        string? tempFile = null;
        try
        {
            if (!Directory.Exists(_zapretManager.ListsPath))
            {
                Directory.CreateDirectory(_zapretManager.ListsPath);
            }

            string fullPath = ResolveSafeListPath(fileName);
            tempFile = Path.Combine(_zapretManager.ListsPath, $".{fileName}.{Guid.NewGuid():N}.tmp");

            using (var fs = new FileStream(
                tempFile,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough))
            using (var sw = new StreamWriter(fs, System.Text.Encoding.UTF8))
            {
                sw.Write(content);
                sw.Flush();
                fs.Flush(true);
            }

            File.Move(tempFile, fullPath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            LastError = $"Ошибка сохранения файла '{fileName}': {ex.Message}";
            try { if (tempFile != null && File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            return false;
        }
    }

    public async Task<bool> SaveListContentAsync(string fileName, string content)
    {
        LastError = null;
        string? tempFile = null;
        try
        {
            if (!Directory.Exists(_zapretManager.ListsPath))
            {
                Directory.CreateDirectory(_zapretManager.ListsPath);
            }

            string fullPath = ResolveSafeListPath(fileName);
            tempFile = Path.Combine(_zapretManager.ListsPath, $".{fileName}.{Guid.NewGuid():N}.tmp");

            await using (var fs = new FileStream(
                tempFile,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough | FileOptions.Asynchronous))
            await using (var sw = new StreamWriter(fs, System.Text.Encoding.UTF8))
            {
                await sw.WriteAsync(content);
                await sw.FlushAsync();
                await fs.FlushAsync();
            }

            File.Move(tempFile, fullPath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            LastError = $"Ошибка сохранения файла '{fileName}': {ex.Message}";
            try { if (tempFile != null && File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            return false;
        }
    }

    public static string NormalizeDomain(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string domain = raw.Trim().ToLowerInvariant();

        int hash = domain.IndexOf('#');
        if (hash >= 0) domain = domain[..hash];

        domain = domain.Trim();
        if (string.IsNullOrWhiteSpace(domain)) return string.Empty;

        if (domain.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            domain = domain.Substring(8);
        else if (domain.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            domain = domain.Substring(7);

        int slash = domain.IndexOf('/');
        if (slash >= 0) domain = domain.Substring(0, slash);

        int colon = domain.IndexOf(':');
        if (colon >= 0) domain = domain.Substring(0, colon);

        return domain.Trim().TrimEnd('.');
    }

    public static bool ContainsDomainEntry(string fileContent, string domain)
    {
        string target = NormalizeDomain(domain);
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(fileContent))
            return false;

        using var reader = new StringReader(fileContent);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;

            int commentIndex = trimmed.IndexOf('#');
            if (commentIndex >= 0)
                trimmed = trimmed.Substring(0, commentIndex).Trim();

            if (string.Equals(trimmed, target, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public async Task<bool> AppendDomainAsync(string fileName, string domain)
    {
        string cleanDomain = NormalizeDomain(domain);
        if (string.IsNullOrWhiteSpace(cleanDomain)) return false;

        try
        {
            string fullPath = ResolveSafeListPath(fileName);
            string existing = string.Empty;
            if (File.Exists(fullPath))
            {
                existing = await File.ReadAllTextAsync(fullPath);
                if (ContainsDomainEntry(existing, cleanDomain))
                {
                    return true; // Already exists as a separate domain entry
                }
            }

            string toAppend = existing.Length == 0 || existing.EndsWith("\n") || existing.EndsWith("\r")
                ? $"{cleanDomain}{Environment.NewLine}"
                : $"{Environment.NewLine}{cleanDomain}{Environment.NewLine}";

            string newContent = existing + toAppend;
            return await SaveListContentAsync(fileName, newContent);
        }
        catch (Exception ex)
        {
            LastError = $"Ошибка добавления домена: {ex.Message}";
            return false;
        }
    }
}
