namespace MujVykaz.Models;

public enum EntryType
{
    Office,         // Práce (kancelář / dílna)
    HomeOffice,     // Home Office (HO)
    Vacation,       // Dovolená
    Doctor,         // Lékař
    BusinessTrip,   // Pracovní cesta (CN)
    Break           // Ručně zadaná přestávka / oběd
}

public enum ApprovalStatus
{
    Draft,          // Rozpracováno
    Submitted,      // Odesláno ke schválení
    Approved,       // Schváleno zaměstnavatelem (zamčeno)
    Rejected        // Zamítnuto (nepočítá se do uznaného času, dokud se neopraví)
}

public class TimeBlock
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public TimeOnly StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    public EntryType Type { get; set; } = EntryType.Office;

    // Údaje vázané ke konkrétní aktivitě
    public string Note { get; set; } = string.Empty;
    public bool IsBusinessTrip { get; set; }
    public bool CrossedBorder { get; set; }
    public string BorderCountry { get; set; } = string.Empty;
    public TimeOnly? BorderCrossingTime { get; set; }

    public TimeSpan GetDuration(TimeOnly? currentTime = null)
    {
        var end = EndTime ?? currentTime ?? TimeOnly.FromDateTime(DateTime.Now);
        return end > StartTime ? end - StartTime : TimeSpan.Zero;
    }
}

public class WorkDay
{
    public DateOnly Date { get; set; }
    public List<TimeBlock> Blocks { get; set; } = new();

    // Obecná poznámka k celému dni
    public string Note { get; set; } = string.Empty;

    // Schvalovací workflow a zámek
    public ApprovalStatus Status { get; set; } = ApprovalStatus.Draft;
    public string ReviewerNote { get; set; } = string.Empty;
    public bool IsLocked => Status == ApprovalStatus.Approved;
}

public class UserSettings
{
    public string UserName { get; set; } = string.Empty;
    public string PersonalNumber { get; set; } = string.Empty;
    public double DailyFundHours { get; set; } = 8.0;
    public bool EnableAutoLunch { get; set; } = true;      // Globální přepínač auto-oběda
    public int AutoLunchMinutes { get; set; } = 30;
    public double AutoLunchAfterHours { get; set; } = 6.0;
    public string DefaultBorderCountry { get; set; } = "Německo";
}