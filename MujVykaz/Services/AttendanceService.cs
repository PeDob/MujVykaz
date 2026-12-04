using System.Text.Json;
using Microsoft.JSInterop;
using MujVykaz.Models;

namespace MujVykaz.Services;

public class AttendanceService
{
    private readonly IJSRuntime _js;
    private const string DaysStorageKey = "mujvykaz_days_v1";
    private const string SettingsStorageKey = "mujvykaz_settings_v1";

    private Dictionary<DateOnly, WorkDay> _days = new();
    public UserSettings Settings { get; private set; } = new();
    private bool _isLoaded = false;

    public AttendanceService(IJSRuntime js)
    {
        _js = js;
    }

    public async Task InitializeAsync()
    {
        if (_isLoaded) return;

        var settingsJson = await _js.InvokeAsync<string?>("localStorage.getItem", SettingsStorageKey);
        if (!string.IsNullOrWhiteSpace(settingsJson))
        {
            Settings = JsonSerializer.Deserialize<UserSettings>(settingsJson) ?? new UserSettings();
        }

        var daysJson = await _js.InvokeAsync<string?>("localStorage.getItem", DaysStorageKey);
        if (!string.IsNullOrWhiteSpace(daysJson))
        {
            var list = JsonSerializer.Deserialize<List<WorkDay>>(daysJson) ?? new();
            _days = list.ToDictionary(d => d.Date, d => d);
        }

        _isLoaded = true;
    }

    public async Task SaveSettingsAsync(UserSettings settings)
    {
        Settings = settings;
        var json = JsonSerializer.Serialize(Settings);
        await _js.InvokeVoidAsync("localStorage.setItem", SettingsStorageKey, json);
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
        await PersistDaysAsync();
    }

    // Hromadné odeslání všech rozpracovaných dnů v měsíci ke schválení
    public async Task<int> SubmitMonthForApprovalAsync(int year, int month)
    {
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
            await PersistDaysAsync();
        }
        return count;
    }

    private async Task PersistDaysAsync()
    {
        var json = JsonSerializer.Serialize(_days.Values.OrderBy(d => d.Date).ToList());
        await _js.InvokeVoidAsync("localStorage.setItem", DaysStorageKey, json);
    }

    public async Task<string> ToggleClockInOutAsync(EntryType defaultWorkType = EntryType.Office)
    {
        await InitializeAsync();
        var today = DateOnly.FromDateTime(DateTime.Now);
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

    // Výpočet čistého času za den (Draft, Submitted i Approved se počítají; Rejected ne)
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

    // Součet naplánované/vybrané dovolené v daném měsíci (v hodinách)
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

    public string ExportAllToJson()
    {
        var backup = new
        {
            Settings,
            Days = _days.Values.OrderBy(d => d.Date).ToList()
        };
        return JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true });
    }
}