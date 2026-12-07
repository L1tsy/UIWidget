using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace OneUIWidget.Services;

public sealed class UpdateService
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/L1tsy/UIWidget/releases/latest";

    public sealed record UpdateCheckResult(bool HasUpdate, string? DownloadUrl, string? UpdatedAtIso, string Message);

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OneUIWidget-Updater/1.0");
        return client;
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(string? lastInstalledAssetUpdatedAt)
    {
        try
        {
            var json = await Http.GetStringAsync(LatestReleaseApiUrl);
            using var doc = JsonDocument.Parse(json);

            if (!doc.RootElement.TryGetProperty("assets", out var assets))
                return new UpdateCheckResult(false, null, null, "В релизе не найдены файлы.");

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString();
                if (!string.Equals(name, "UIWidget.exe", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(name, "OneUIWidget.exe", StringComparison.OrdinalIgnoreCase))
                    continue;

                var downloadUrl = asset.GetProperty("browser_download_url").GetString();
                var updatedAtStr = asset.GetProperty("updated_at").GetString();

                if (string.IsNullOrWhiteSpace(downloadUrl) || string.IsNullOrWhiteSpace(updatedAtStr))
                    continue;

                var exePath = Environment.ProcessPath;
                var localTimeUtc = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)
                    ? File.GetLastWriteTimeUtc(exePath)
                    : DateTime.MinValue;

                bool newerByTime = DateTime.TryParse(updatedAtStr, out var remoteUtc) &&
                                   remoteUtc.ToUniversalTime() > localTimeUtc.AddMinutes(1);
                bool differentMarker = !string.Equals(lastInstalledAssetUpdatedAt, updatedAtStr, StringComparison.Ordinal);

                if (newerByTime && differentMarker)
                {
                    return new UpdateCheckResult(true, downloadUrl, updatedAtStr, "Доступна новая версия UI Widget!");
                }

                return new UpdateCheckResult(false, null, updatedAtStr, "У вас уже установлена последняя версия.");
            }

            return new UpdateCheckResult(false, null, null, "Файл OneUIWidget.exe не найден в последнем релизе.");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, null, null, $"Ошибка проверки обновлений: {ex.Message}");
        }
    }

    public async Task<bool> DownloadAndApplyUpdateAsync(string downloadUrl)
    {
        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe)) return false;

        var dir = Path.GetDirectoryName(currentExe)!;
        var tempExe = Path.Combine(dir, "OneUIWidget.exe.new");
        var updaterBat = Path.Combine(Path.GetTempPath(), "oneuiwidget_update.cmd");

        try
        {
            using var stream = await Http.GetStreamAsync(downloadUrl);
            await using (var fs = File.Create(tempExe))
            {
                await stream.CopyToAsync(fs);
            }

            var script = $"""
@echo off
timeout /t 2 /nobreak >nul
move /y "{tempExe}" "{currentExe}" >nul
start "" "{currentExe}"
del "%~f0"
""";
            File.WriteAllText(updaterBat, script);

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{updaterBat}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });

            return true;
        }
        catch
        {
            try { if (File.Exists(tempExe)) File.Delete(tempExe); } catch { }
            return false;
        }
    }
}
