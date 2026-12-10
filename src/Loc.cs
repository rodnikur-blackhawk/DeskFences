using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace DeskFences
{
    /// <summary>
    /// UI language. The Ukrainian text in the code is the key; English comes from the table below.
    /// A string missing from the table simply stays Ukrainian.
    /// </summary>
    internal static class L
    {
        [DllImport("kernel32.dll")]
        static extern ushort GetUserDefaultUILanguage();

        /// <summary>True while the UI is in English.</summary>
        public static bool En;

        /// <summary>"uk", "en" or empty / anything else = follow the Windows display language.</summary>
        public static void Set(string lang)
        {
            if (lang == "uk") En = false;
            else if (lang == "en") En = true;
            else
            {
                // CurrentUICulture can be overridden per thread or by the process. Follow the Windows
                // display language selected for this user, then fall back to .NET's UI culture if needed.
                string ui;
                try { ui = CultureInfo.GetCultureInfo(GetUserDefaultUILanguage()).TwoLetterISOLanguageName; }
                catch { ui = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName; }
                En = ui != "uk" && ui != "ru" && ui != "be";
            }
        }

        public static string T(string uk)
        {
            if (!En || uk == null) return uk;
            string en;
            return Table.TryGetValue(uk, out en) ? en : uk;
        }

        public static string F(string ukFormat, params object[] args) { return string.Format(T(ukFormat), args); }

        /// <summary>Culture for dates in the clock.</summary>
        public static CultureInfo Culture
        {
            get
            {
                var c = CultureInfo.CurrentCulture;
                bool slavic = c.TwoLetterISOLanguageName == "uk" || c.TwoLetterISOLanguageName == "ru" || c.TwoLetterISOLanguageName == "be";
                if (En && slavic) return CultureInfo.GetCultureInfo("en-GB");
                if (!En && c.TwoLetterISOLanguageName != "uk") return CultureInfo.GetCultureInfo("uk-UA");
                return c;
            }
        }

        static readonly Dictionary<string, string> Table = new Dictionary<string, string>
        {
            // sections and rules
            { "Новий розділ", "New section" },
            { "Програми", "Apps" },
            { "Папки", "Folders" },
            { "Документи", "Documents" },
            { "Медіа", "Media" },
            { "Архіви", "Archives" },
            { "Інше", "Other" },
            { "Автоматично збирати", "Collect automatically" },
            { "Розкладати нові значки по розділах", "Sort new icons into sections" },
            { "Нічого (лише вручну)", "Nothing (manual only)" },
            { " (усе нерозподілене)", " (everything unsorted)" },

            // section window
            { "Вгору (Backspace)", "Up (Backspace)" },
            { "Пошук (Ctrl+F)", "Search (Ctrl+F)" },
            { "Меню розділу", "Section menu" },
            { "Пошук…", "Search…" },
            { "Пошук", "Search" },
            { "Вибрати папку", "Choose folder" },
            { "ІМ’Я", "NAME" },
            { "ЗМІНЕНО", "MODIFIED" },
            { "Цей розділ ще не прив’язаний до папки", "This section is not linked to a folder yet" },
            { "Папку не знайдено:\n", "Folder not found:\n" },
            { "Немає доступу до папки", "Access to the folder is denied" },
            { "Нічого не знайдено", "Nothing found" },
            { "Перетягніть сюди значки з інших розділів або файли з Провідника", "Drag icons here from other sections or files from File Explorer" },
            { "Папка порожня", "This folder is empty" },
            { "Б", "B" }, { "КБ", "KB" }, { "МБ", "MB" }, { "ГБ", "GB" }, { "ТБ", "TB" },
            { "\nРозмір: ", "\nSize: " },
            { "\nЗмінено: ", "\nModified: " },
            { "Папка для розділу «{0}»", "Folder for the section “{0}”" },
            { "Папка для нового розділу", "Folder for the new section" },
            { "Розділ «{0}» буде прибрано. Його значки нікуди не зникнуть — вони перейдуть до інших розділів за правилами.",
              "The section “{0}” will be removed. Its icons won’t disappear — they will move to other sections by the rules." },
            { "Розділ «{0}» буде прибрано. Його значки нікуди не зникнуть — вони повернуться на робочий стіл.",
              "The section “{0}” will be removed. Its icons won’t disappear — they will go back to the desktop." },
            { "Розділ «{0}» буде прибрано з робочого столу. Файли в папці залишаться на місці.",
              "The section “{0}” will be removed from the desktop. The files in the folder stay where they are." },
            { "Видалити розділ?", "Delete section?" },

            // section menu
            { "Відкрити папку робочого столу", "Open desktop folder" },
            { "Оновити", "Refresh" },
            { "Вставити", "Paste" },
            { "Вигляд", "View" },
            { "Великі значки", "Large icons" },
            { "Середні значки", "Medium icons" },
            { "Малі значки", "Small icons" },
            { "Список", "List" },
            { "Розширення файлів", "File name extensions" },
            { "Приховані файли", "Hidden files" },
            { "Сортування", "Sort by" },
            { "Довільно (перетягуванням)", "Custom (drag to arrange)" },
            { "Ім’я", "Name" },
            { "Дата зміни", "Date modified" },
            { "Тип", "Type" },
            { "Розмір", "Size" },
            { "За зростанням", "Ascending" },
            { "За спаданням", "Descending" },
            { "Упорядкувати один раз", "Arrange once" },
            { "За ім’ям", "By name" },
            { "За датою зміни", "By date modified" },
            { "За типом", "By type" },
            { "За розміром", "By size" },
            { "Перейменувати розділ", "Rename section" },
            { "Змінити папку…", "Change folder…" },
            { "Розгорнути", "Expand" },
            { "Згорнути", "Collapse" },
            { "Закріпити положення і розмір", "Lock position and size" },
            { "Видалити розділ", "Delete section" },

            // item menu
            { "Відкрити", "Open" },
            { "Відкрити в Провіднику", "Open in File Explorer" },
            { "Відкрити за допомогою…", "Open with…" },
            { "Показати в Провіднику", "Show in File Explorer" },
            { "Перемістити в розділ", "Move to section" },
            { "На робочий стіл", "To the desktop" },
            { "Вирізати", "Cut" },
            { "Копіювати", "Copy" },
            { "Копіювати шлях", "Copy as path" },
            { "Перейменувати", "Rename" },
            { "Видалити", "Delete" },
            { "Властивості", "Properties" },
            { "Таке ім’я вже є", "That name is taken" },
            { "У цій папці вже є «{0}». Виберіть інше ім’я.", "This folder already contains “{0}”. Choose another name." },
            { "Гаразд", "OK" },
            { "Скасувати", "Cancel" },

            // tray
            { "DeskFences запущено", "DeskFences is running" },
            { "Значки робочого столу розкладено по розділах. Перетягуйте їх між розділами, а налаштування — у значку в треї.",
              "Your desktop icons are now in sections. Drag them between sections; settings are in the tray icon." },
            { "Новий розділ-папка…", "New folder section…" },
            { "Розкласти значки автоматично", "Auto-arrange icons" },
            { "Розкласти автоматично?", "Arrange automatically?" },
            { "Усі значки, які ви перетягували вручну (і ті, що лежать просто на робочому столі), знову розійдуться по розділах за правилами (Програми, Папки, Документи…). Файли не переміщуються.",
              "All icons you placed by hand (including those lying right on the desktop) will be sorted into sections by the rules again (Apps, Folders, Documents…). Files are not moved." },
            { "Розкласти", "Arrange" },
            { "Сховати всі розділи", "Hide all sections" },
            { "Замінити робочий стіл Windows (без його меню й виділення)", "Replace the Windows desktop (no native menu or selection)" },
            { "Годинник", "Clock" },
            { "\nРозташування: ", "\nLocation: " },
            { "\nАдреса: ", "\nURL: " },
            { "Відкрити розташування файлу", "Open file location" },
            { "Таймер вимкнення", "Shutdown timer" },
            { "Таймер вимкнення…", "Shutdown timer…" },
            { "Комп’ютер вимкнеться через:", "Shut down the PC in:" },
            { "год", "h" },
            { "хв", "min" },
            { "{0} хв", "{0} min" },
            { "{0} год", "{0} h" },
            { "{0} год {1} хв", "{0} h {1} min" },
            { "Вимкнеться о {0}", "Shuts down at {0}" },
            { "Задайте, через скільки вимкнути комп’ютер", "Set when the PC should shut down" },
            { "Запустити", "Start" },
            { "Перезапустити", "Restart timer" },
            { "Пауза · {0}", "Paused · {0}" },
            { "Вимкнення через {0}", "Shutdown in {0}" },
            { "Пауза", "Pause" },
            { "Продовжити", "Resume" },
            { "Скасувати таймер", "Cancel timer" },
            { "Таймер вимкнення на паузі", "Shutdown timer paused" },
            { "DeskFences: таймер вимкнення", "DeskFences: shutdown timer" },
            { "Кошик і Цей комп’ютер", "Recycle Bin and This PC" },
            { "Пункти в меню робочого столу", "Desktop context menu items" },
            { "Непрозорість фону", "Background opacity" },
            { "Розмиття фону", "Background blur" },
            { "Запускати разом з Windows", "Start with Windows" },
            { "Папка налаштувань", "Settings folder" },
            { "Мова", "Language" },
            { "Перемістити сюди", "Move here" },
            { "Перемістити в %1", "Move to %1" },
            { "Копіювати в %1", "Copy to %1" },
            { "Створити ярлик у %1", "Create link in %1" },
            { "Робочий стіл", "Desktop" },
            { "Тема", "Theme" },
            { "Темна", "Dark" },
            { "Світла", "Light" },
            { "Як у Windows", "Same as Windows" },
            { "Вихід", "Exit" },

            // clock, system icons, shell
            { "DeskFences — Годинник", "DeskFences — Clock" },
            { "DeskFences — Робочий стіл", "DeskFences — Desktop" },
            { "Показувати секунди", "Show seconds" },
            { "Сховати годинник", "Hide clock" },
            { "Системні значки", "System icons" },
            { "Цей комп’ютер", "This PC" },
            { "Кошик", "Recycle Bin" },
            { "Очистити кошик", "Empty Recycle Bin" },
            { "Керування комп’ютером", "Computer Management" },
            { "Новий розділ DeskFences", "New DeskFences section" },
            { "Розділ DeskFences", "DeskFences section" },
        };
    }
}
