using System.Text.Json;
using Microsoft.JSInterop;
using MujVykaz.Models;
using MujVykaz.Services.Storage;

namespace MujVykaz.Services;

public class AttendanceService
{
    private readonly IJSRuntime _js;
    private readonly List<IAttendanceStorage> _providers;
    private const string ActiveProviderStorageKey = "mujvykaz_active_provider";

    private readonly Dictionary<DateOnly, WorkDay> _days = new();
    private readonly HashSet<string> _loadedMonths = new();

    public IReadOnlyList<IAttendanceStorage> AvailableProviders => _providers;
    public IAttendanceStorage ActiveProvider { get; private set; }
    public UserSettings Settings { get; private set; } = new();

    private bool _isInitialized = false;

    public AttendanceService(IJSRuntime js, IEnumerable<IAttendanceStorage> providers)
    {
        _js = js;
        _providers = providers.ToList();
        ActiveProvider = _providers.First(p => p.Key == "local");
    }

    public async Task InitializeAsync()
    {
        if (_isInitialized) return;

        foreach (var provider in _providers)
        {
            try
            {
                await provider.InitializeAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Poskytovatel {provider.Key} se neinicializoval (poběží lokálně): {ex.Message}");
            }
        }

        // Obnovení naposledy zvoleného zdroje dat (výchozí je "local")
        var savedKey = await _js.InvokeAsync<string?>("localStorage.getItem", ActiveProviderStorageKey);
        if (!string.IsNullOrWhiteSpace(savedKey))
        {
            var found = _providers.FirstOrDefault(p => p.Key == savedKey);
            if (found != null && (!found.RequiresAuth || found.IsConnected))
            {
                ActiveProvider = found;
            }
        }

        await ReloadSettingsFromActiveProviderAsync();
        _isInitialized = true;
    }

    // Přepnutí větve úložiště (např. "local", "gdrive", "onedrive")
    public async Task<bool> SwitchProviderAsync(string providerKey, bool connectIfNeeded = true)
    {
        var target = _providers.FirstOrDefault(p => p.Key == providerKey);
        if (target == null) return false;

        if (target.RequiresAuth && !target.IsConnected && connectIfNeeded)
        {
            var connected = await target.ConnectAsync();
            if (!connected) return false;
        }

        ActiveProvider = target;
        await _js.InvokeVoidAsync("localStorage.setItem", ActiveProviderStorageKey, target.Key);

        // Vyčištění paměti a načtení dat z nové větve
        _days.Clear();
        _loadedMonths.Clear();
        await ReloadSettingsFromActiveProviderAsync();
        return true;
    }

    public async Task DisconnectActiveProviderAsync()
    {
        if (ActiveProvider.RequiresAuth)
        {
            await ActiveProvider.DisconnectAsync();
        }
        await SwitchProviderAsync("local", connectIfNeeded: false);
    }

    private async Task ReloadSettingsFromActiveProviderAsync()
    {
        // Pokud je zvolen cloud, ale vypršel token, čteme bezpečně z lokální zálohy, dokud se uživatel znovu nepřihlásí
        if (ActiveProvider.RequiresAuth && !ActiveProvider.IsConnected)
        {
            var local = _providers.First(p => p.Key == "local");
            Settings = await local.LoadSettingsAsync() ?? new UserSettings();
            return;
        }

        Settings = await ActiveProvider.LoadSettingsAsync() ?? new UserSettings();
    }

    public async Task SaveSettingsAsync(UserSettings settings)
    {
        Settings = settings;

        // Vždy ukládáme lokální kopii + do aktivní větve (pokud je připojena)
        var local = _providers.First(p => p.Key == "local");
        await local.SaveSettingsAsync(Settings);

        if (ActiveProvider.Key != "local" && ActiveProvider.IsConnected)
        {
            await ActiveProvider.SaveSettingsAsync(Settings);
        }
    }

    public async Task EnsureMonthLoadedAsync(int year, int month)
    {
        var monthKey = $"{year}-{month:D2}";
        if (_loadedMonths.Contains(monthKey)) return;

        List<WorkDay> loadedDays;
        if (ActiveProvider.RequiresAuth && !ActiveProvider.IsConnected)
        {
            var local = _providers.First(p => p.Key == "local");
            loadedDays = await local.LoadMonthAsync(year, month);
        }
        else
        {
            loadedDays = await ActiveProvider.LoadMonthAsync(year, month);
        }

        foreach (var d in loadedDays)
        {
            _days[d.Date] = d;
        }

        _loadedMonths.Add(monthKey);
    }

    public WorkDay GetOrCreateDay(DateOnly date)
    {
        if (!_days.TryGetValue(date, out var day))
        {
            day = new WorkDay { Date = date };
            _days[date] = day;
        }
        return day;
    }

    public async Task SaveDayAsync(WorkDay day)
    {
        _days[day.Date] = day;
        await PersistMonthAsync(day.Date.Year, day.Date.Month);
    }

    private async Task PersistMonthAsync(int year, int month)
    {
        var monthDays = _days.Values
            .Where(d => d.Date.Year == year && d.Date.Month == month &&
                        (d.Blocks.Any() || !string.IsNullOrWhiteSpace(d.Note) || d.Status != ApprovalStatus.Draft))
            .OrderBy(d => d.Date)
            .ToList();

        // Lokální záloha běží vždy (ochrana proti výpadku internetu)
        var local = _providers.First(p => p.Key == "local");
        await local.SaveMonthAsync(year, month, monthDays);

        if (ActiveProvider.Key != "local" && ActiveProvider.IsConnected)
        {
            await ActiveProvider.SaveMonthAsync(year, month, monthDays);
        }
    }

    public async Task<int> SubmitMonthForApprovalAsync(int year, int month)
    {
        await EnsureMonthLoadedAsync(year, month);
        int count = 0;
        int daysInMonth = DateTime.DaysInMonth(year, month);

        for (int d = 1; d <= daysInMonth; d++)
        {
            var date = new DateOnly(year, month, d);
            if (_days.TryGetValue(date, out var day) && day.Status == ApprovalStatus.Draft && day.Blocks.Any())
            {
                day.Status = ApprovalStatus.Submitted;
                count++;
            }
        }

        if (count > 0)
        {
            await PersistMonthAsync(year, month);
        }
        return count;
    }

    public async Task<string> ToggleClockInOutAsync(EntryType defaultWorkType = EntryType.Office)
    {
        await InitializeAsync();
        var today = DateOnly.FromDateTime(DateTime.Now);
        await EnsureMonthLoadedAsync(today.Year, today.Month);

        var now = TimeOnly.FromDateTime(DateTime.Now);
        now = new TimeOnly(now.Hour, now.Minute);

        var day = GetOrCreateDay(today);
        if (day.IsLocked)
            return "Dnešní den je již schválen a zamčen.";

        var openBlock = day.Blocks.LastOrDefault(b => b.EndTime == null);

        if (openBlock != null)
        {
            openBlock.EndTime = now;
            await SaveDayAsync(day);
            return $"Zapsán odchod v {now:HH:mm}";
        }
        else
        {
            day.Blocks.Add(new TimeBlock
            {
                StartTime = now,
                EndTime = null,
                Type = defaultWorkType
            });
            await SaveDayAsync(day);
            return $"Zapsán příchod v {now:HH:mm}";
        }
    }

    public TimeSpan CalculateDayNetTime(WorkDay day)
    {
        if (day.Status == ApprovalStatus.Rejected)
            return TimeSpan.Zero;

        TimeSpan workTime = TimeSpan.Zero;
        TimeSpan excusedTime = TimeSpan.Zero;
        TimeSpan manualBreak = TimeSpan.Zero;

        foreach (var block in day.Blocks)
        {
            var dur = block.GetDuration();
            switch (block.Type)
            {
                case EntryType.Office:
                case EntryType.HomeOffice:
                case EntryType.BusinessTrip:
                    workTime += dur;
                    break;
                case EntryType.Vacation:
                case EntryType.Doctor:
                    excusedTime += dur;
                    break;
                case EntryType.Break:
                    manualBreak += dur;
                    break;
            }
        }

        if (manualBreak > TimeSpan.Zero)
        {
            workTime = workTime > manualBreak ? workTime - manualBreak : TimeSpan.Zero;
        }
        else if (Settings.EnableAutoLunch && workTime.TotalHours > Settings.AutoLunchAfterHours)
        {
            var lunch = TimeSpan.FromMinutes(Settings.AutoLunchMinutes);
            workTime = workTime > lunch ? workTime - lunch : TimeSpan.Zero;
        }

        return workTime + excusedTime;
    }

    public double GetMonthVacationHours(int year, int month)
    {
        int daysInMonth = DateTime.DaysInMonth(year, month);
        TimeSpan vacationSpan = TimeSpan.Zero;

        for (int d = 1; d <= daysInMonth; d++)
        {
            var date = new DateOnly(year, month, d);
            if (_days.TryGetValue(date, out var day) && day.Status != ApprovalStatus.Rejected)
            {
                foreach (var b in day.Blocks.Where(x => x.Type == EntryType.Vacation))
                {
                    vacationSpan += b.GetDuration();
                }
            }
        }
        return vacationSpan.TotalHours;
    }

    public double GetMonthlyFundHours(int year, int month)
    {
        int daysInMonth = DateTime.DaysInMonth(year, month);
        int workDays = 0;

        for (int d = 1; d <= daysInMonth; d++)
        {
            var date = new DateOnly(year, month, d);
            if (IsWorkDay(date)) workDays++;
        }

        return workDays * Settings.DailyFundHours;
    }

    public double GetFundUpToDateHours(DateOnly upToDate)
    {
        int workDays = 0;
        for (int d = 1; d <= upToDate.Day; d++)
        {
            var date = new DateOnly(upToDate.Year, upToDate.Month, d);
            if (IsWorkDay(date)) workDays++;
        }
        return workDays * Settings.DailyFundHours;
    }

    public bool IsWorkDay(DateOnly date)
    {
        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            return false;

        return !IsCzechPublicHoliday(date);
    }

    public static bool IsCzechPublicHoliday(DateOnly date)
    {
        var fixedHolidays = new (int Month, int Day)[]
        {
            (1, 1), (5, 1), (5, 8), (7, 5), (7, 6),
            (9, 28), (10, 28), (11, 17), (12, 24), (12, 25), (12, 26)
        };

        if (fixedHolidays.Contains((date.Month, date.Day)))
            return true;

        var easterSunday = GetEasterSunday(date.Year);
        return date == easterSunday.AddDays(-2) || date == easterSunday.AddDays(1);
    }

    private static DateOnly GetEasterSunday(int year)
    {
        int a = year % 19;
        int b = year / 100;
        int c = year % 100;
        int d = b / 4;
        int e = b % 4;
        int f = (b + 8) / 25;
        int g = (b - f + 1) / 3;
        int h = (19 * a + b - d - g + 15) % 30;
        int i = c / 4;
        int k = c % 4;
        int l = (32 + 2 * e + 2 * i - h - k) % 7;
        int m = (a + 11 * h + 22 * l) / 451;
        int month = (h + l - 7 * m + 114) / 31;
        int day = ((h + l - 7 * m + 114) % 31) + 1;
        return new DateOnly(year, month, day);
    }

    private class FullBackupDto
    {
        public UserSettings? Settings { get; set; }
        public List<WorkDay>? Days { get; set; }
    }

    public async Task<string> ExportAllToJsonAsync()
    {
        // Ujistíme se, že máme načtený alespoň aktuální rok
        int currentYear = DateTime.Now.Year;
        for (int m = 1; m <= 12; m++)
        {
            await EnsureMonthLoadedAsync(currentYear, m);
        }

        var backup = new FullBackupDto
        {
            Settings = Settings,
            Days = _days.Values
                .Where(d => d.Blocks.Any() || !string.IsNullOrWhiteSpace(d.Note) || d.Status != ApprovalStatus.Draft)
                .OrderBy(d => d.Date)
                .ToList()
        };
        return JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true });
    }

    public async Task<int> ImportFromJsonAsync(string json)
    {
        var backup = JsonSerializer.Deserialize<FullBackupDto>(json);
        if (backup == null) return 0;

        if (backup.Settings != null)
        {
            await SaveSettingsAsync(backup.Settings);
        }

        if (backup.Days == null || !backup.Days.Any()) return 0;

        // Seskupíme dny po měsících a uložíme do aktivní větve úložiště
        var byMonth = backup.Days.GroupBy(d => (d.Date.Year, d.Date.Month));
        foreach (var group in byMonth)
        {
            await EnsureMonthLoadedAsync(group.Key.Year, group.Key.Month);
            foreach (var day in group)
            {
                _days[day.Date] = day;
            }
            await PersistMonthAsync(group.Key.Year, group.Key.Month);
        }

        return backup.Days.Count;
    }
}