# ZapretDesktop (ZapretGUI) — Handover & Architectural Guide for AI Agents

Этот документ составлен для ИИ-агентов, которые будут работать над проектом ZapretDesktop. Здесь собрана вся ключевая информация об архитектуре, путях к файлам, дизайн-системе, правилах сборки и известных задачах.

---

## 1. О проекте (Executive Summary)

**ZapretDesktop (ZapretGUI)** — это современное десктопное приложение для Windows на платформе **WPF (.NET 10 / .NET 9, C# 13)**.
Приложение служит графической оболочкой (GUI) для:
1. **Zapret (версия 1.10.4)** — утилита обхода замедления и блокировок YouTube, Discord и веб-сайтов на основе перехвата пакетов через WinDivert (`winws.exe`).
2. **Telegram MTProto WebSocket Proxy** (Flowseal `tg-ws-proxy`) — встроенный прокси-сервер для бесперебойной работы Telegram без внешних VPN.

**Ключевой функционал:**
- Автоматический выбор и запуск пресетов стратегий (BAT-файлы `general*.bat` и `service.bat`).
- Редактирование пользовательских списков сайтов (`lists/list-general-user.txt`, `list-exclude-user.txt`, `ipset-exclude-user.txt`).
- Автозапуск со стартом Windows (через реестр/планировщик) и сворачивание в системный трей.
- Встроенная диагностика сервисов (проверка доступности YouTube, Discord, TCP/TLS рукопожатия, пинг).
- Фоновый рендеринг процедурной шелковой волны Direct3D (`WaveBackground.cs`) с нулевыми GC-аллокациями.
- Надежное управление процессами через **Win32 Job Object** (`KILL_ON_JOB_CLOSE`) — ни один дочерний `winws.exe` или `tg_ws_proxy.exe` не останется висеть в системе при закрытии или сбое GUI.

---

## 2. Структура каталогов и ключевые файлы

```
F:\Antigravity/
├── ZapretDesktop.exe                  # Основной релизный бинарник (Single-file, self-contained)
├── ZapretDesktop.exe.lnk              # Ярлык приложения
├── Start_Zapret_GUI.bat               # Батник быстрого запуска
├── zapret-discord-youtube-1.10.4/     # АКТИВНЫЙ бэкенд Zapret v1.10.4
│   ├── bin/winws.exe                  # Драйверный бинарник WinDivert / Zapret
│   ├── lists/                         # Списки доменов и IP (включая *-user.txt)
│   ├── general*.bat                   # Пресеты стратегий
│   └── service.bat                    # Управление Win-службой
├── tgproxy/                           # Бэкенд Telegram WebSocket Proxy (tg_ws_proxy.exe)
├── ZapretGUI/                         # ИСХОДНЫЙ КОД ПРОЕКТА
│   ├── ZapretGUI.csproj               # Файл проекта (.NET 10.0-windows / nullable / C# 13)
│   ├── App.xaml / App.xaml.cs         # Глобальные DynamicResource стили, кисти тем, Mutex одиночного запуска
│   ├── MainWindow.xaml / .cs          # Главное безрамочное окно Liquid Glass, WindowChrome, трей, WndProc
│   ├── Controls/
│   │   ├── WaveBackground.cs          # Процедурная шелковая волна: DrawingContext OnRender, 11 нитей, алмазные искры
│   │   └── ColorPickerControl.xaml    # Векторный палитровый колорпикер
│   ├── Models/
│   │   ├── TestTarget.cs              # Сервисы диагностики (YouTube, Discord и др.) с векторными иконками
│   │   └── ZapretConfig.cs            # Модели пресетов BAT-скриптов
│   ├── Services/
│   │   ├── ZapretManager.cs           # Поиск winws.exe, парсинг bat, автоопределение 1.10.4, запуск и логи
│   │   ├── DiagnosticService.cs       # Проверка доступности ресурсов (DNS, TCP, TLS Handshake, HTTP)
│   │   ├── TelegramProxyManager.cs    # Управление tg_ws_proxy.exe
│   │   ├── JobObjectService.cs        # Win32 Job Object (KILL_ON_JOB_CLOSE)
│   │   ├── SettingsManager.cs         # Хранение настроек в %APPDATA%\ZapretGUI\settings.json
│   │   └── ListManager.cs             # Чтение и запись пользовательских списков
│   └── ViewModels/
│       ├── MainViewModel.cs           # Центральная ViewModel: темы, стили, пресеты, телеметрия, навигация
│       ├── TelegramViewModel.cs       # ViewModel настроек Telegram прокси
│       └── RelayCommand.cs            # Легковесный ICommand
```

> **Примечание:** Папки `PS2_Game_Archive` и `tg-ws-proxy-1.11.1` в корне `F:\Antigravity` являются отдельными проектами пользователя — их трогать **запрещено**.

---

## 3. Критические правила сборки (.NET SDK)

### ⚠️ ОШИБКА GIT BASH (Строго запрещено использовать Git Bash для сборки)
Если запускать `dotnet build` или `dotnet publish` из терминала Git Bash / MSYS2, сборка падает с фатальной ошибкой:
`C:\Program Files\dotnet\sdk\...\NuGet.targets(782,5): error : Value cannot be null. (Parameter 'path')`
**Причина:** Git Bash подменяет переменные окружения `TEMP` и `TMP` на `/tmp` (Unix-формат), который ломает NuGet внутри MSBuild.

### ✅ Правильный способ сборки:
Выполнять команды **только в нативном PowerShell или Windows CMD**:

```cmd
# 1. Автоматическая сборка в 1 команду (упакует zapret + tgproxy и создаст единый автономный exe):
publish.bat

# Результат сборки:
# Release\ZapretDesktop.exe  (автономный single-file, не требует .NET)

# 2. Очистка кэша компилятора (сбрасывает размер папки исходников до ~17 МБ для отправки агентам/на GitHub):
clean.bat
```

---

## 4. Дизайн-система: Obsidian / Zinc Glassmorphism

Мы ушли от старого «синего супа» (`#0B132B`, `#131F37`, `#2A3A54`) к премиальному графитовому матовому стеклу (стиль macOS / Linear / Raycast).

### 4.1. Цветовая палитра тёмной темы:
- **Базовый фон окна (`Brush.Background`):** `#F40B0D13` / `#0B0C10` (глубокий обсидиан).
- **Карточки первого уровня (`Brush.SurfaceCard` / `Surface`):** `#CC14161D` / `#D913161F` (полупрозрачный тёмный графит с микро-контрастом).
- **Вложенные подложки и поля (`Brush.SubCard`):** `#B31C1F28` / `#B81B1F2B`.
- **Стеклянная грань карточек (`Brush.Border` / `Brush.GlassBorder`):** `#14FFFFFF` (белый с прозрачностью 8%). Это создаёт эффект матового стекла без грубых цветных контуров.
- **При наведении (`Brush.BorderHover`):** `#28FFFFFF` (16% белого).
- **Боковая панель и шапка:** Прозрачные (`Transparent`) поверх деликатного свечения волны (Opacity="0.22"). Не глушить их сплошной заливкой.

### 4.2. Акценты и кнопки:
- **Основной акцент (`Brush.Accent` / `AccentButtonStyle`):** Благородный индиго-кобальт `#3B82F6` (при наведении `#2563EB`) с контрастным белым текстом `#FFFFFF`.
- **Никаких ядовито-голубых кнопок (`#38BDF8`)** с белым текстом (плохая читаемость).
- **Никаких белых слепящих таблеток (`#DBEAFE`)** посреди тёмной темы. Для переключателей-пилюль (`ChoiceRadioButtonStyle`):
  - Фон выбранного: `#263B82F6` (15% акцента);
  - Рамка выбранного: `#803B82F6` (50% акцента);
  - Текст выбранного: `#93C5FD`.

### 4.3. Скроллбар (`ModernScrollBarThumbStyle` в `App.xaml`):
- Ширина: 5–6 px.
- Ползунок: полупрозрачный `#24FFFFFF` (при наведении `#48FFFFFF`, при перетаскивании `#3B82F6`).

### 4.4. Типографика и иконки:
- **Без эмодзи-мусора:** Убирать текстовые эмодзи (🚀, ⚡, 🧹, 🔍, 📦) из кнопок и заголовков.
- Использовать либо строгий читаемый текст, либо аккуратные моноширинные векторные `Path` с `StrokeThickness="1.5"`.
- Шрифт: встроенный Inter (`Fonts/Inter-*.ttf`).

### 4.5. Диагностика (`DiagnosticService.cs`):
- Время полного HTTPS-рукопожатия (DNS + TCP + TLS + HTTP GET) обычно составляет 120–250 мс. Порог зелёного индикатора: `ms < 300` (чтобы живые сервисы отображались спокойным изумрудным `#10B981`, а не тревожным оранжевым треугольником).
- Текст статуса в карточках диагностики не должен обрезаться на полуслове.

---

## 5. Известные особенности и задачи для улучшения

1. **Рамка окна и закругления в тёмных темах (`MainWindow.xaml`):**
   - Пользователь обратил внимание, что в некоторых темах вокруг закругленных углов окна может появляться паразитный коричневатый или ступенчатый артефакт границы, либо углы становятся квадратными в светлой теме.
   - Требуется проверить обработку DWM / WindowChrome (`AllowsTransparency`, `WindowStyle="None"`, `DwmSetWindowAttribute` с `DWMWA_WINDOW_CORNER_PREFERENCE`, стили `Border` внешнего контейнера окна).
2. **Анимации и микро-взаимодействия:**
   - Добавить деликатные анимации при наведении на карточки (подсветка грани, плавный переход кистей через `Storyboard`).
3. **Безопасность данных пользователя:**
   - Не затирать файлы `*-user.txt` в папке `lists/` при обновлениях.
   - Не запускать глобальный `pip install` или скрипты автоупаковки архивов (пользователь прямо просил не тратить на это ресурсы).

---

## 6. Контакты и правила взаимодействия
- Пользователь общается на русском языке, ценит лаконичность, аккуратный код, внимание к деталям в дизайне и безупречную стабильность сборки.
- После изменений в исходниках `ZapretGUI` всегда собирать проект командой `dotnet publish` через PowerShell и проверять успешность билда.

---

## Дизайн-система (редизайн)
- Палитра — только `Theme/ThemeManager.cs` (две темы: Light / Dark). Ресурсы `Brush.*`/`Color.*` записываются в `Application.Resources`; в XAML — только `DynamicResource`. Старые цветовые темы (MenuTheme) сведены: LightGlass → Light, остальные → Dark.
- Стили, иконки (`Icon.*`, 24-grid, stroke 2) и текстовые стили (`Text.*`) — в `App.xaml`. Использование иконки: `<ContentControl Style="{StaticResource Icon}" Content="{StaticResource Icon.Home}"/>`.
- Без стекла, градиентов, теней, волны и эмодзи. Карточки: радиус 10, рамка 1px; контролы: радиус 7.
- Окно без `AllowsTransparency`: на Win11 углы и рамку рисует DWM (DWMWCP_ROUND + DWMWA_BORDER_COLOR), на Win10 — рамка 1px у `WindowRootBorder`.
- Статусные цвета (точки): зелёный #2F9E62, синий #2F7BD6, оранжевый #D9822B, красный #D64A40, нейтральный #9B9893.

## Дизайн «стекло + сцена» (раунд 3)
- Палитра: `Theme/ThemeManager.cs` — тема (Dark/Light) × акцент (`UiAccent`: Amethyst / Steel / Graphite, Настройки → Внешний вид). По умолчанию тёмная.
  Поверхности полупрозрачные (`Brush.SurfaceCard` и т.п.), карточки — `Brush.Glass` + грань `Brush.GlassEdge`. Для попапов/тултипов — непрозрачный `Brush.Elevated`.
  Основная кнопка — светлая «пилюля» `Brush.Primary`/`Brush.OnPrimary`. Цвета статусов берутся из `ThemeManager.Status*Hex` (без зелёного/синего).
- Фон: `Controls/AmbientScene.cs` (первый ребёнок корневого Grid в MainWindow). Слои: градиент (без размытия) → ореол + световые лучи (OnRender, BlurEffect 22) → Viewport3D с 9 кубами → зерно. Рифлёного стекла больше нет. Сайдбар почти непрозрачный, карточки — тёмное тонированное стекло (контраст текста ≥ 4.5:1).
  DP: `Mode` (← `SceneMode`: On/Busy/Paused/Error/Off), `IsHero` (← IsHomeView; на других страницах сцена размывается и затемняется), `ShowCubes` (← EnableAmbientGlow), `ShowRibs` (← EnableWaveEffect), `Animate` (← EnableAnimations).
  Курсор: Mouse.GetPosition в цикле CompositionTarget.Rendering (параллакс камеры/кубов, подсветка полос). При переходе в On — кубы собираются пружиной с каскадом + световая волна.
- Подсветка карточек: `Controls/CardSpotlight.cs`, цвет `Color.Spotlight`.
- Переходы страниц: триггер в стилях `PageScroll`/`FillPage` — каждому элементу с этими стилями нужен локальный `<…RenderTransform><TranslateTransform/></…>`.

## ESP-рамки на кубах (раунд 5)
- `Controls/AmbientScene.cs`: слой `EspLayer` (FrameworkElement, OnRender) поверх Viewport3D. Для каждого куба 8 углов проецируются через `_sceneVisual.TransformToAncestor(_viewport)` (model transform → `_clusterTransform`) → 2D-прямоугольник.
- Рисуется: тонкая рамка + уголки, подпись сверху (`box/node/pkt/dpi/sni/tls/quic/hop/rst/seg N.N`, случайно меняется), дистанция `x.xm` снизу справа, полоска «здоровья» слева. Одна цель «залочена» (акцент `Color.Spotlight`, анимация захвата, пунктир к центру, `[lock]`), цель меняется каждые 2.5–5.5 с.
- Движение: каждый куб блуждает (сумма синусов со случайными частотами) + случайные «толчки» на пружине (`UpdateRandomEvents`).
- DP `ShowEsp` ← `EnableEspOverlay` (VM) ← `SettingsManager.EffectEsp` (по умолчанию true). Тумблер «ESP-рамки» в Настройки → Эффекты. Видимость слоя = ShowCubes && ShowEsp; прозрачность зависит от focus (на не-главных страницах почти скрыт).

---

## 7. Обновление v2.1.0: Полный аудит (39 пунктов), tg-ws-proxy v1.11.4 и надежность

В версии 2.1.0 реализован полный комплекс архитектурных и защитных доработок:

### 7.1. Безопасность процессов и путей (`ProcessOwnershipHelper.cs`)
- Нативный Win32 P/Invoke через `QueryFullProcessImageNameW` вместо нестабильного `Process.MainModule`.
- Сравнение путей `PathsEqual` с нормализацией кавычек и регистра `OrdinalIgnoreCase`.
- Проверка активных TCP слушателей IPv4 и IPv6 (`GetExtendedTcpTable` с `TCP_TABLE_OWNER_PID_LISTENER`).
- Запрещено слепое завершение процессов по имени (`taskkill /im winws.exe`). Процессы завершаются строго по проверенному дереву PID и совпадению исполняемого файла приложения.

### 7.2. Безопасность и целостность Payload (`PayloadExtractor.cs`)
- Для запусков под Администратором среда выполнения изолируется в `%ProgramData%\ZapretDesktop\runtime\` с жесткими правами (LocalSystem / Admins: FullControl, Users: ReadAndExecute).
- Целостность критических бинарников (`.exe`, `.dll`, `.sys`, `.bat`, `.bin`) проверяется по SHA-256 напрямую из встроенного архива ресурсов (`PayloadExtractor.VerifyFileAgainstPayload`).
- Распаковка выполняется атомарно через `.staging_*` папки с защитой от ZipSlip.
- Пользовательские файлы `lists/*-user.txt` и флаги `utils/*.enabled` автоматически мигрируют и **никогда не перезаписываются**.

### 7.3. Управление Zapret (`ZapretManager.cs`)
- Все переходы состояния защищены через асинхронный `SemaphoreSlim _lifecycleLock`.
- Служба Windows помечается маркером в реестре `ZapretDesktopOwned = 1` в ключе службы `HKLM\SYSTEM\CurrentControlSet\Services\zapret` — внешние службы не конфликтуют.
- Поддержка отката TCP timestamps (`netsh int tcp set global timestamps=disabled/enabled`) при остановке и выходе из приложения.
- Прямой вызов `sc.exe` и `netsh.exe` через `ProcessStartInfo` (без `cmd.exe /c`).

### 7.4. Telegram Proxy v1.11.4 (`TelegramProxyManager.cs`, `tgproxy`)
- Движок `tg_ws_proxy.exe` обновлен до версии **1.11.4**.
- Сборка выполнена через PyInstaller со специальным CLI-спеком `packaging/cli_windows.spec` (без тяжелых GUI библиотек tkinter/customtkinter, с поддержкой сертификатов certifi и логирования).
- Поддержка параметров `--cfproxy-domain` и нового `--cfproxy-worker-domain` (Cloudflare Worker MTProto Reverse Proxy).
- Снэпшоты конфигурации (`ActiveConfigSnapshot`) и баннер ожидания перезапуска в UI при изменении параметров.

### 7.5. Диагностика и бенчмарк (`DiagnosticService.cs`)
- Реальный WebSocket Handshake (`ClientWebSocket`) на `wss://gateway.discord.gg` для Discord Gateway.
- Проверка загрузки видеопотока YouTube через чтение первых 16 КБ чанка CDN.
- Параллельное тестирование пресетов в бенчмарке стратегий с возможностью **Паузы / Возобновления** (`ToggleBenchmarkPauseCommand`).
- Диагностика пользовательских доменов (`list-*-user.txt`) прямо из вкладки «Диагностика».

### 7.6. Оптимизация UI и рендеринга
- `AmbientScene.cs`: при отсутствии движения (`!animate`) или в фоне сцена мгновенно уходит в `_isSettled`, отключая затратные вызовы рендера и снижая нагрузку на CPU/GPU до 0%.
- `CardSpotlight.cs`: кэширование RadialGradientBrush и Pen.
- Трей: четкий рендеринг иконки через `SystemInformation.SmallIconSize` без мыльного масштабирования.

### 7.7. Тестирование (`ZapretGUI.Tests`)
- Проект `ZapretGUI.Tests` (.NET 10 xUnit) с тестами на безопасность путей, списков, лимитов логов и хеширования.
- Запуск тестов: `dotnet test ZapretGUI.Tests -c Release`.
