Skyline Shell 1.0.0
============

English · Русский · Українська (see below)


ENGLISH
-------

What it is
  Skyline Shell gives Windows 11 a macOS-style look: a menu bar at the top of the screen (app menus, tray icons,
  Wi-Fi, sound, battery, Control Center, clock) and a macOS-style dock at the bottom that replaces the
  Windows taskbar. Everything can be switched off again at any time.

Requirements
  Windows 11, or Windows 10 version 2004 or later, 64-bit. Nothing else: .NET is included.
  Tip: create a restore point first (Start > type "restore point" > Create a restore point > Create).

Install
  1. Run SkylineShell-Setup-1.0.0.exe. No administrator rights are needed; it installs for your Windows user only
     (into %LOCALAPPDATA%\Programs\SkylineShell).
  2. Windows SmartScreen may say "Windows protected your PC", because the installer is not signed.
     Click "More info", then "Run anyway".
  3. Pick a language and the options you want ("Launch Skyline Shell at login", "Create a desktop shortcut"),
     then click Finish. Skyline Shell starts.

  Portable version (no installation): unpack SkylineShell-Portable-1.0.0.zip to a folder of your choice and run
  SkylineShell.exe from there. If Windows blocks it, right-click the zip > Properties > tick "Unblock" > OK, and
  unpack again.

First run
  - The menu bar appears at the top, and the dock replaces the Windows taskbar at the bottom (your taskbar
    pins are copied into the dock).
  - Your tray icons move into the menu bar (some are behind the arrow next to them).
  - Win+A opens the Skyline Shell Control Center instead of Windows Quick Settings.
  - Notifications from Telegram, mail and other apps appear as macOS-style banners at the top right; click
    the clock for the list. If none arrive, open Preferences > General > Notifications (it can turn Windows
    notifications back on if a "debloat" tool switched them off) and restart Telegram once.
  - Dock icon size: right-click the dock's separator line > Icon Size, or hold Ctrl and scroll over the dock.
  - If the bar and dock look solid instead of blurred, turn on Settings > Personalization > Colors >
    Transparency effects.
  - Settings: right-click the menu bar > Preferences… (or start Skyline Shell again from the Start menu).
  - Each part can be switched off on its own in Preferences > General > Modules (menu bar, dock, tray icons,
    Win+A). Switching "Enable Skyline Shell" off brings the classic Windows look back at once.
  - Windhawk or any other tool is not needed.

How to quit
  - Right-click the menu bar > Quit Skyline Shell. The normal Windows taskbar and tray icons come back.
  - Or Preferences > General > "Restore classic Windows look and quit": the same, and Skyline Shell is also
    removed from startup. Start it again from the Start menu ("SkylineShell") whenever you like.

If something goes wrong (emergency commands)
  Press Win+R, paste one of these lines and press Enter
  (portable version: use the path of your own SkylineShell.exe instead):

    "%LOCALAPPDATA%\Programs\SkylineShell\SkylineShell.exe" --restore-all
        Everything back to the classic Windows look: taskbar, tray icons, cursors; quits Skyline Shell and removes
        it from startup. Also in the Start menu: "Skyline Shell - Restore classic Windows look".
    "%LOCALAPPDATA%\Programs\SkylineShell\SkylineShell.exe" --restore-taskbar
        Only brings the Windows taskbar back (and turns the dock off).
    "%LOCALAPPDATA%\Programs\SkylineShell\SkylineShell.exe" --restore-cursors
        Only writes your own mouse cursors back.

Uninstall
  Settings > Apps > Installed apps > Skyline Shell > Uninstall. The uninstaller first brings the classic taskbar,
  tray icons and cursors back, closes Skyline Shell, removes it from startup, and deletes its files and settings.
  Portable version: run SkylineShell.exe --restore-all, then delete the folder and %APPDATA%\SkylineShell.


РУССКИЙ
-------

Что это
  Skyline Shell придаёт Windows 11 вид macOS: строка меню вверху экрана (меню приложений, значки трея, Wi-Fi,
  звук, батарея, Пункт управления, часы) и док в стиле macOS внизу вместо панели задач Windows.
  Всё это можно в любой момент выключить.

Требования
  Windows 11 или Windows 10 версии 2004 и новее, 64-бит. Больше ничего не нужно: .NET уже внутри.
  Совет: сначала создайте точку восстановления («Пуск» > «точка восстановления» > «Создать»).

Установка
  1. Запустите SkylineShell-Setup-1.0.0.exe. Права администратора не нужны; программа ставится только для
     вашего пользователя (в %LOCALAPPDATA%\Programs\SkylineShell).
  2. Фильтр SmartScreen может показать «Система Windows защитила ваш компьютер», потому что установщик
     не подписан. Нажмите «Подробнее», затем «Выполнить в любом случае».
  3. Выберите язык и нужные параметры («Запускать Skyline Shell при входе в Windows», «Ярлык на рабочем столе»)
     и нажмите «Завершить». Skyline Shell запустится.

  Портативная версия (без установки): распакуйте SkylineShell-Portable-1.0.0.zip в любую папку и запустите
  оттуда SkylineShell.exe. Если Windows блокирует запуск: правый щелчок по zip > Свойства > отметьте
  «Разблокировать» > ОК и распакуйте заново.

Первый запуск
  - Вверху появляется строка меню, а внизу док заменяет панель задач Windows (закреплённые значки панели
    задач переносятся в док).
  - Значки трея переезжают в строку меню (часть из них — за стрелкой рядом).
  - Win+A открывает Пункт управления Skyline Shell вместо быстрых настроек Windows.
  - Уведомления из Telegram, почты и других программ появляются баннерами справа вверху, как в macOS;
    список — по щелчку на часах. Если их нет, откройте Preferences > General > Notifications (там можно снова
    включить уведомления Windows, если их отключила программа-«оптимизатор») и один раз перезапустите Telegram.
  - Размер значков дока: правый щелчок по линии-разделителю дока > Icon Size, или Ctrl + колесо мыши над доком.
  - Если строка меню и док не размыты, а сплошные, включите Параметры > Персонализация > Цвета >
    Эффекты прозрачности.
  - Настройки: правый щелчок по строке меню > Preferences… (или снова запустите Skyline Shell из меню «Пуск»).
  - Каждую часть можно выключить отдельно: Preferences > General > Modules (строка меню, док, значки
    трея, Win+A). Выключатель «Enable Skyline Shell» сразу возвращает классический вид Windows.
  - Windhawk и другие программы не нужны.

Как выйти
  - Правый щелчок по строке меню > Quit Skyline Shell. Обычная панель задач и значки трея возвращаются.
  - Или Preferences > General > «Restore classic Windows look and quit»: то же самое, плюс Skyline Shell
    убирается из автозагрузки. Снова запустить можно из меню «Пуск» («Skyline Shell»).

Если что-то пошло не так (аварийные команды)
  Нажмите Win+R, вставьте одну из строк и нажмите Enter
  (портативная версия: укажите путь к своему SkylineShell.exe):

    "%LOCALAPPDATA%\Programs\SkylineShell\SkylineShell.exe" --restore-all
        Всё возвращается к классическому виду Windows: панель задач, значки трея, курсоры; Skyline Shell
        закрывается и убирается из автозагрузки. Есть и в меню «Пуск»: «Skyline Shell - Вернуть классический
        вид Windows».
    "%LOCALAPPDATA%\Programs\SkylineShell\SkylineShell.exe" --restore-taskbar
        Только возвращает панель задач Windows (и выключает док).
    "%LOCALAPPDATA%\Programs\SkylineShell\SkylineShell.exe" --restore-cursors
        Только возвращает ваши курсоры мыши.

Удаление
  Параметры > Приложения > Установленные приложения > Skyline Shell > Удалить. Программа удаления сначала
  возвращает классическую панель задач, значки трея и курсоры, закрывает Skyline Shell, убирает его из
  автозагрузки и удаляет его файлы и настройки.
  Портативная версия: выполните SkylineShell.exe --restore-all, затем удалите папку и %APPDATA%\SkylineShell.


УКРАЇНСЬКА
----------

Що це
  Skyline Shell надає Windows 11 вигляду macOS: рядок меню вгорі екрана (меню програм, значки трею, Wi-Fi,
  звук, батарея, Пункт керування, годинник) і док у стилі macOS унизу замість панелі завдань Windows.
  Усе це можна будь-коли вимкнути.

Вимоги
  Windows 11 або Windows 10 версії 2004 і новіше, 64-біт. Більше нічого не потрібно: .NET уже всередині.
  Порада: спершу створіть точку відновлення («Пуск» > «точка відновлення» > «Створити»).

Встановлення
  1. Запустіть SkylineShell-Setup-1.0.0.exe. Права адміністратора не потрібні; програма встановлюється лише
     для вашого користувача (у %LOCALAPPDATA%\Programs\SkylineShell).
  2. Фільтр SmartScreen може показати «Windows захистила ваш комп'ютер», бо інсталятор не підписаний.
     Натисніть «Докладніше», потім «Усе одно запустити».
  3. Виберіть мову й потрібні параметри («Запускати Skyline Shell під час входу у Windows», «Ярлик на робочому
     столі») і натисніть «Завершити». Skyline Shell запуститься.

  Портативна версія (без встановлення): розпакуйте SkylineShell-Portable-1.0.0.zip у будь-яку папку й запустіть
  звідти SkylineShell.exe. Якщо Windows блокує запуск: правий клік по zip > Властивості > позначте
  «Розблокувати» > OK і розпакуйте знову.

Перший запуск
  - Угорі з'являється рядок меню, а внизу док замінює панель завдань Windows (закріплені значки панелі
    завдань переносяться в док).
  - Значки трею переїжджають у рядок меню (частина з них — за стрілкою поруч).
  - Win+A відкриває Пункт керування Skyline Shell замість швидких налаштувань Windows.
  - Сповіщення з Telegram, пошти та інших програм з'являються банерами праворуч угорі, як у macOS;
    список — за кліком на годиннику. Якщо їх немає, відкрийте Preferences > General > Notifications (там можна
    знову ввімкнути сповіщення Windows, якщо їх вимкнула програма-«оптимізатор») і один раз перезапустіть Telegram.
  - Розмір значків дока: правий клік по лінії-роздільнику дока > Icon Size, або Ctrl + коліщатко миші над доком.
  - Якщо рядок меню й док не розмиті, а суцільні, увімкніть Параметри > Персоналізація > Кольори >
    Ефекти прозорості.
  - Налаштування: правий клік по рядку меню > Preferences… (або знову запустіть Skyline Shell із меню «Пуск»).
  - Кожну частину можна вимкнути окремо: Preferences > General > Modules (рядок меню, док, значки трею,
    Win+A). Вимикач «Enable Skyline Shell» одразу повертає класичний вигляд Windows.
  - Windhawk та інші програми не потрібні.

Як вийти
  - Правий клік по рядку меню > Quit Skyline Shell. Звичайна панель завдань і значки трею повертаються.
  - Або Preferences > General > «Restore classic Windows look and quit»: те саме, а ще Skyline Shell
    прибирається з автозавантаження. Знову запустити можна з меню «Пуск» («Skyline Shell»).

Якщо щось пішло не так (аварійні команди)
  Натисніть Win+R, вставте один із рядків і натисніть Enter
  (портативна версія: вкажіть шлях до свого SkylineShell.exe):

    "%LOCALAPPDATA%\Programs\SkylineShell\SkylineShell.exe" --restore-all
        Усе повертається до класичного вигляду Windows: панель завдань, значки трею, курсори; Skyline Shell
        закривається й прибирається з автозавантаження. Є й у меню «Пуск»: «Skyline Shell - Повернути
        класичний вигляд Windows».
    "%LOCALAPPDATA%\Programs\SkylineShell\SkylineShell.exe" --restore-taskbar
        Лише повертає панель завдань Windows (і вимикає док).
    "%LOCALAPPDATA%\Programs\SkylineShell\SkylineShell.exe" --restore-cursors
        Лише повертає ваші курсори миші.

Видалення
  Параметри > Програми > Інстальовані програми > Skyline Shell > Видалити. Програма видалення спершу повертає
  класичну панель завдань, значки трею й курсори, закриває Skyline Shell, прибирає його з автозавантаження та
  видаляє його файли й налаштування.
  Портативна версія: виконайте SkylineShell.exe --restore-all, потім видаліть папку та %APPDATA%\SkylineShell.
