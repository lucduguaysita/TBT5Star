using System.Text.Json;

namespace TBT5Star
{
    /// <summary>Settings the window itself needs before any page loads, in %LOCALAPPDATA%\TBT5Star\settings.json.</summary>
    internal sealed class AppSettings
    {
        /// <summary>Relaunch through the UAC prompt at every start, unless already elevated.</summary>
        public bool AlwaysRunAsAdmin { get; set; }

        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TBT5Star", "settings.json");

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        public static AppSettings Current { get; } = Load();

        private static AppSettings Load()
        {
            try
            {
                return File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings()
                    : new AppSettings();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return new AppSettings(); // unreadable: start with the defaults rather than not at all
            }
        }

        /// <summary>Writes the settings; false if the file could not be written.</summary>
        public bool Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
