using System;
using System.IO;

namespace QuotaBar
{
    internal static class AppDataPaths
    {
        private static string DataDirectory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    ProductInfo.Name);
            }
        }

        public static string GetFile(string name)
        {
            Directory.CreateDirectory(DataDirectory);
            return Path.Combine(DataDirectory, name);
        }

        public static void MigrateLegacyFiles()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            ImportPreferences(Path.Combine(local, "Codex Usage Overlay Lite"), DataDirectory);
            ImportPreferences(AppDomain.CurrentDomain.BaseDirectory, DataDirectory);

            // Diagnostic reports belong to the previous install, never to the new profile.
            DeleteLegacyFile("snapshot.txt");
            DeleteLegacyFile("reset-radar-snapshot.txt");
        }

        internal static void ImportPreferences(string source, string destination)
        {
            if (!Directory.Exists(source))
                return;
            string[] persistentFiles = new[]
            {
                "settings.ini",
                "usage-cache.ini",
                "reset-radar-cache.json",
                "reset-radar-state.ini"
            };
            foreach (string name in persistentFiles)
            {
                string legacyPath = Path.Combine(source, name);
                string targetPath = Path.Combine(destination, name);
                if (!File.Exists(legacyPath) || File.Exists(targetPath))
                    continue;
                try
                {
                    Directory.CreateDirectory(destination);
                    File.Copy(legacyPath, targetPath, false);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void DeleteLegacyFile(string name)
        {
            string legacyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
            try
            {
                if (File.Exists(legacyPath))
                    File.Delete(legacyPath);
            }
            catch
            {
            }
        }
    }
}
