using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace LensDrop
{
    public static class LanguageManager
    {
        private static readonly string ConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LensDrop",
            "language.txt"
        );

        public static string CurrentLanguageMode { get; private set; } = "System";
        public static string ResolvedLanguageCode { get; private set; } = "en";

        public static event Action? LanguageChanged;

        public static void Initialize()
        {
            string saved = "System";
            try
            {
                if (File.Exists(ConfigPath))
                    saved = File.ReadAllText(ConfigPath).Trim();
            }
            catch { }

            ApplyLanguage(saved, savePreference: false);
        }

        public static void ApplyLanguage(string languageMode, bool savePreference = true)
        {
            CurrentLanguageMode = string.IsNullOrWhiteSpace(languageMode) ? "System" : languageMode;

            string resolved = CurrentLanguageMode == "System"
                ? (CultureInfo.InstalledUICulture.TwoLetterISOLanguageName.Equals("id", StringComparison.OrdinalIgnoreCase) ? "id" : "en")
                : (CurrentLanguageMode.Equals("id", StringComparison.OrdinalIgnoreCase) ? "id" : "en");

            ResolvedLanguageCode = resolved;

            var culture = new CultureInfo(resolved == "id" ? "id-ID" : "en-US");
            Thread.CurrentThread.CurrentCulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;

            string langUri = $"Languages/Strings.{resolved}.xaml";
            var newDict = new ResourceDictionary { Source = new Uri(langUri, UriKind.Relative) };

            var merged = Application.Current.Resources.MergedDictionaries;
            var existingLang = merged.FirstOrDefault(d =>
                d.Source != null && d.Source.OriginalString.Contains("Languages/Strings.", StringComparison.OrdinalIgnoreCase));

            if (existingLang != null)
            {
                int idx = merged.IndexOf(existingLang);
                merged[idx] = newDict;
            }
            else
            {
                merged.Add(newDict);
            }

            if (savePreference)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
                    File.WriteAllText(ConfigPath, CurrentLanguageMode);
                }
                catch { }
            }

            LanguageChanged?.Invoke();
        }

        public static string Get(string key, params object[] args)
        {
            string raw = Application.Current.TryFindResource(key) as string ?? key;
            return args.Length > 0 ? string.Format(raw, args) : raw;
        }
    }
}