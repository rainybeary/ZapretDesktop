# ZapretGUI (ZapretDesktop) — Исходный код проекта

Современный графический интерфейс на WPF (.NET 10.0-windows / C# 13) для управления утилитой **Zapret** (обход блокировок YouTube, Discord и веб-ресурсов) и встроенным **Telegram MTProto WebSocket Proxy** (Flowseal tg-ws-proxy).

---

## 🏗 Архитектура проекта

Проект построен по паттерну **MVVM (Model-View-ViewModel)** без тяжелых внешних MVVM-фреймворков (легковесный `RelayCommand`).

```
ZapretGUI/
├── Controls/
│   ├── WaveBackground.cs            # Процедурная шелковая волна: Direct3D OnRender, 11 струн, алмазные искры, пульсирующий glow
│   ├── ColorPickerControl.xaml      # Векторный палитровый колорпикер
│   └── ColorPickerControl.xaml.cs
├── Converters/
│   └── ValueConverters.cs           # WPF ValueConverters (BooleanToVisibility, Inverse, etc.)
├── Fonts/
│   └── Inter-*.ttf                  # Встроенный геометрический гротеск Inter
├── Models/
│   ├── TestTarget.cs                # Модели сервисов для диагностики (YouTube, Discord, etc.) с SVG-векторами
│   └── ZapretConfig.cs              # Модель пресетов BAT-скриптов
├── Services/
│   ├── ZapretManager.cs             # Управление процессом winws.exe, парсинг BAT, перехват логов
│   ├── TelegramProxyManager.cs      # Управление фоновым процессом tg_ws_proxy.exe
│   ├── JobObjectService.cs          # Win32 Job Object (KILL_ON_JOB_CLOSE) — защита от зависших процессов
│   ├── DiagnosticService.cs         # Проверка доступности ресурсов по HTTP/TCP
│   ├── SettingsManager.cs           # Хранение настроек в %APPDATA%\ZapretGUI\settings.json
│   ├── ListManager.cs               # Управление списками доменов и ipset
│   └── ZapretToolsService.cs        # Проверка и установка WinDivert / служб
├── ViewModels/
│   ├── MainViewModel.cs             # Главная ViewModel: темы, пресеты, навигация, волна, телеметрия
│   ├── TelegramViewModel.cs         # ViewModel страницы Telegram Proxy
│   └── RelayCommand.cs              # ICommand реализация
├── tgproxy/
│   ├── tg_ws_proxy.exe              # Автономный бинарник прокси без окна (PyInstaller)
│   ├── LICENSE                      # MIT Лицензия Flowseal
│   └── docs/RU/CfProxy.md           # Документация Cloudflare fallback
├── App.xaml / App.xaml.cs           # Глобальные DynamicResource стили, кисти, темы, Mutex одиночного запуска
├── MainWindow.xaml / .cs            # Главное безрамочное Liquid Glass окно, WindowChrome, WM_GETMINMAXINFO
├── ZapretGUI.csproj                 # Файл проекта .NET 10
└── app.manifest                     # UAC Administrator манифест и Per-Monitor V2 DPI
```

---

## 🎨 Ключевые фичи интерфейса (Liquid Glass UI)

1. **Window Styling & Maximization**:
   * Безрамочное окно с `WindowChrome` и акрилово-стеклянным размытием DWM BlurBehind (`SetWindowCompositionAttribute`).
   * Корректная обработка Win32-сообщения `WM_GETMINMAXINFO` в `WndProc` — при максимизации окно строго вписывается в `rcWork` монитора, не перекрывая и не оставляя щелей у панели задач, `CornerRadius` переключается с 16 на 0.
2. **Процедурная шелковая волна (`WaveBackground.cs`)**:
   * Отрисовка через `DrawingContext` с 0 GC-аллокаций за кадр.
   * Динамический эмиссионный пульсирующий ореол (`_radialGlow` и `_horizGlow`), дышащий в ритме защиты.
   * 32 мерцающие алмазные искры и перекрестные вспышки.
   * Шейдерный `BlurEffect` для создания мягкого бархатного тумана за карточками (слайдер/пресеты в настройках).
3. **Палитры тем и цветов**:
   * Темы оформления: *Глубокий Космос* (`#0B132B`), *Чистый Оникс* (`#08090D`), *Киберпанк* (`#120A24`), *Северное Сияние* (`#061510`), *Закатный Аметист* (`#180914`), *Светлое Стекло* (`#EAF2FB`).
   * Выбор цвета волны: *Циан*, *Сапфир*, *Аметист*, *Изумруд*, *Роза*, *Янтарь*, *Серебро*.
4. **Надёжность процессов (Windows Job Object)**:
   * Все дочерние процессы (`winws.exe`, `tg_ws_proxy.exe`) привязаны к Job Object флагом `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`. При любом закрытии или падении GUI процессы гарантированно завершаются.
   * Глобальный Mutex в `App.xaml.cs` запрещает запуск двух копий и восстанавливает уже открытое окно из трея.

---

## 🚀 Сборка проекта

### Требования
* .NET 10.0 SDK (или .NET 9.0 SDK)
* Windows 10 (1809+) или Windows 11

### Команда обычной сборки
```bash
dotnet build -c Release
```

### Команда публикации единого исполняемого файла (Single-File, автономный, всё внутри)
```bash
publish.bat
```
Скрипт автоматически упакует zapret и tgproxy в Payload и соберёт один автономный `Release\ZapretDesktop.exe` (~89.5 МБ). Другу или пользователю не требуется устанавливать .NET или распаковывать папки — всё работает из одного файла.

### Очистка кэша компилятора для отправки (сброс веса до ~17 МБ)
```bash
clean.bat
```
