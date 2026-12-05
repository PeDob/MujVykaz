using System.Text.Json;
using Microsoft.JSInterop;
using MujVykaz.Models;

namespace MujVykaz.Services.Storage;

public class OneDriveProvider : IAttendanceStorage
{
    private readonly IJSRuntime _js;

    // Sem vlož své Application (client) ID z Microsoft Entra (Azure):
    private const string ClientId = "TVOJE_ONEDRIVE_CLIENT_ID";

    public string Key => "onedrive";
    public string DisplayName => "OneDrive (složka MujVykaz)";
    public bool RequiresAuth => true;
    public bool IsConnected { get; private set; }

    public OneDriveProvider(IJSRuntime js) => _js = js;

    public async Task InitializeAsync()
    {
        await _js.InvokeVoidAsync("oneDriveSync.init", ClientId);
        IsConnected = await _js.InvokeAsync<bool>("oneDriveSync.isSignedIn");
    }

    public async Task<bool> ConnectAsync()
    {
        try
        {
            IsConnected = await _js.InvokeAsync<bool>("oneDriveSync.signIn");
            return IsConnected;
        }
        catch
        {
            IsConnected = false;
            return false;
        }
    }

    public async Task DisconnectAsync()
    {
        await _js.InvokeVoidAsync("oneDriveSync.signOut");
        IsConnected = false;
    }

    public async Task<UserSettings?> LoadSettingsAsync()
    {
        if (!IsConnected) return null;
        var json = await _js.InvokeAsync<string?>("oneDriveSync.readJsonFile", "settings.json");
        return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<UserSettings>(json);
    }

    public async Task SaveSettingsAsync(UserSettings settings)
    {
        if (!IsConnected) return;
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        await _js.InvokeVoidAsync("oneDriveSync.writeJsonFile", "settings.json", json);
    }

    public async Task<List<WorkDay>> LoadMonthAsync(int year, int month)
    {
        if (!IsConnected) return new();
        var fileName = $"{year}-{month:D2}.json";
        var json = await _js.InvokeAsync<string?>("oneDriveSync.readJsonFile", fileName);
        return string.IsNullOrWhiteSpace(json) ? new() : (JsonSerializer.Deserialize<List<WorkDay>>(json) ?? new());
    }

    public async Task SaveMonthAsync(int year, int month, List<WorkDay> days)
    {
        if (!IsConnected) return;
        var fileName = $"{year}-{month:D2}.json";
        var json = JsonSerializer.Serialize(days, new JsonSerializerOptions { WriteIndented = true });
        await _js.InvokeVoidAsync("oneDriveSync.writeJsonFile", fileName, json);
    }
}