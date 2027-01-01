using System.IO;
using Shima.Core;
using Xunit;

namespace Shima.Tests;

public sealed class ConfigPrivacyTests
{
    [Fact]
    public void SharingPreservesRecipientPrivacyAndRetentionWhileFullBackupRestoresThem()
    {
        var dir = Directory.CreateTempSubdirectory("Shima-ShareSettings-");
        try
        {
            var sender = new AppConfig
            {
                SurfaceTheme = SurfaceThemeMode.Dark,
                WeatherEnabled = true,
                LyricsEnabled = true,
                ShelfEnabled = true,
                ClipboardRetention = ClipboardRetentionMode.Custom,
                FilesRetention = FilesRetentionMode.Custom,
                ClipboardCustomRetentionMinutes = 10,
                FilesCustomRetentionMinutes = 20,
            };
            var receiver = new AppConfig
            {
                SurfaceTheme = SurfaceThemeMode.Light,
                WeatherEnabled = false,
                LyricsEnabled = false,
                ShelfEnabled = false,
                ClipboardRetention = ClipboardRetentionMode.Never,
                FilesRetention = FilesRetentionMode.OneDay,
                ClipboardCustomRetentionMinutes = 500,
                FilesCustomRetentionMinutes = 600,
            };
            var share = Path.Combine(dir.FullName, "share.json");
            Assert.True(sender.TryExportShareableToFile(share, out var exportError), exportError);
            Assert.True(receiver.TryImportFromFile(share, out var importError), importError);
            Assert.Equal(SurfaceThemeMode.Dark, receiver.SurfaceTheme);
            Assert.False(receiver.WeatherEnabled);
            Assert.False(receiver.LyricsEnabled);
            Assert.False(receiver.ShelfEnabled);
            Assert.Equal(ClipboardRetentionMode.Never, receiver.ClipboardRetention);
            Assert.Equal(FilesRetentionMode.OneDay, receiver.FilesRetention);
            Assert.Equal(500, receiver.ClipboardCustomRetentionMinutes);
            Assert.Equal(600, receiver.FilesCustomRetentionMinutes);

            var backup = Path.Combine(dir.FullName, "backup.json");
            Assert.True(sender.TryExportToFile(backup, out exportError), exportError);
            Assert.True(receiver.TryImportFromFile(backup, out importError), importError);
            Assert.True(receiver.WeatherEnabled);
            Assert.True(receiver.LyricsEnabled);
            Assert.True(receiver.ShelfEnabled);
            Assert.Equal(ClipboardRetentionMode.Custom, receiver.ClipboardRetention);
            Assert.Equal(FilesRetentionMode.Custom, receiver.FilesRetention);
            Assert.Equal(10, receiver.ClipboardCustomRetentionMinutes);
            Assert.Equal(20, receiver.FilesCustomRetentionMinutes);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{broken")]
    public void InvalidConfigurationCanOnlyBeReplacedAfterBackup(string original)
    {
        var dir = Directory.CreateTempSubdirectory("Shima-BackupSettings-");
        try
        {
            var path = Path.Combine(dir.FullName, "config.json");
            File.WriteAllText(path, original);
            // A directory at the backup path blocks copying even when tests run elevated.
            var backup = Directory.CreateDirectory(path + ".corrupt");
            var blocked = AppConfig.LoadFromFile(path);
            blocked.PersistencePathOverride = path;
            Assert.True(blocked.IsReadOnly);
            Assert.False(blocked.TrySave(out _));
            Assert.Equal(original, File.ReadAllText(path));

            backup.Delete();
            var recovered = AppConfig.LoadFromFile(path);
            recovered.PersistencePathOverride = path;
            Assert.False(recovered.IsReadOnly);
            Assert.True(recovered.TrySave(out var error), error);
            Assert.NotEqual(original, File.ReadAllText(path));
            Assert.Equal(original, File.ReadAllText(backup.FullName));
        }
        finally { dir.Delete(recursive: true); }
    }
}
