using MujVykaz.Models;

namespace MujVykaz.Services.Storage;

public interface IAttendanceStorage
{
    string Key { get; }             // Např. "local", "gdrive", "onedrive"
    string DisplayName { get; }     // Např. "Lokálně v prohlížeči", "Google Disk", "OneDrive"
    bool RequiresAuth { get; }      // True pro cloud, False pro lokální
    bool IsConnected { get; }

    Task InitializeAsync();
    Task<bool> ConnectAsync();
    Task DisconnectAsync();

    Task<UserSettings?> LoadSettingsAsync();
    Task SaveSettingsAsync(UserSettings settings);

    Task<List<WorkDay>> LoadMonthAsync(int year, int month);
    Task SaveMonthAsync(int year, int month, List<WorkDay> days);
}