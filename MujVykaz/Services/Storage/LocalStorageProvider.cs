using System.Text.Json;
using Microsoft.JSInterop;
using MujVykaz.Models;

namespace MujVykaz.Services.Storage;

public class LocalStorageProvider : IAttendanceStorage
{
    private readonly IJSRuntime _js;
    public string Key => "local";
    public string DisplayName => "Lokálně v prohlížeči (toto zařízení)";
    public bool RequiresAuth => false;
    public bool IsConnected => true;

    public LocalStorageProvider(IJSRuntime js) => _js = js;

    public Task InitializeAsync() => Task.CompletedTask;
    public Task<bool> ConnectAsync() => Task.FromResult(true);
    public Task DisconnectAsync() => Task.CompletedTask;

    public async Task<UserSettings?> LoadSettingsAsync()
    {
        var json = await _js.InvokeAsync<string?>("localStorage.getItem", "mujvykaz_settings");
        return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<UserSettings>(json);
    }

    public async Task SaveSettingsAsync(UserSettings settings)
    {
        var json = JsonSerializer.Serialize(settings);
        await _js.InvokeVoidAsync("localStorage.setItem", "mujvykaz_settings", json);
    }

    public async Task<List<WorkDay>> LoadMonthAsync(int year, int month)
    {
        var key = $"mujvykaz_month_{year}_{month:D2}";
        var json = await _js.InvokeAsync<string?>("localStorage.getItem", key);
        return string.IsNullOrWhiteSpace(json) ? new() : (JsonSerializer.Deserialize<List<WorkDay>>(json) ?? new());
    }

    public async Task SaveMonthAsync(int year, int month, List<WorkDay> days)
    {
        var key = $"mujvykaz_month_{year}_{month:D2}";
        var json = JsonSerializer.Serialize(days);
        await _js.InvokeVoidAsync("localStorage.setItem", key, json);
    }
}