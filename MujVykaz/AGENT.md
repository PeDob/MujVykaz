# AGENT.md – Architektura a pravidla projektu Můj Výkaz (MujVykaz)

Tento soubor slouží jako technický kontext pro AI asistenty při dalším vývoji a úpravách aplikace.

## 1. Přehled projektu a stack
- **Typ aplikace:** Blazor WebAssembly Standalone PWA (.NET 10, `Microsoft.NET.Sdk.BlazorWebAssembly`).
- **Jazyk UI a domény:** Čeština (`cs-CZ`, nastaveno v `Program.cs` a `wwwroot/index.html`).
- **UI Framework:** Bootstrap 5 (výchozí šablona Blazor) + vlastní rozvržení s ukotvenou hlavičkou a rolovací tabulkou dnů (`height: calc(100vh - 3.5rem)`).
- **Balíčky:** `ClosedXML` (pro klientský export do `.xlsx`), `Microsoft.AspNetCore.Components.WebAssembly`. Nepřidávat zbytečné externí JS/Blazor wrappery pro `localStorage`, používat vestavěný `IJSRuntime`.

## 2. Architektura a struktura složek
Aplikace je navržena jako **Local-First / Client-Only** bez vlastního backendového serveru:
- `Models/AttendanceModels.cs` – Datové modely (`WorkDay`, `TimeBlock`, `UserSettings`, enumy `EntryType` a `ApprovalStatus`).
- `Services/AttendanceService.cs` – Centrální stavová a výpočetní služba (registrovaná jako `Scoped`). Řídí výpočty fondu, svátků, salda, auto-oběda a přepínání úložišť.
- `Services/Storage/` – Vrstva perzistence oddělená přes rozhraní `IAttendanceStorage`:
  - `LocalStorageProvider.cs` (`key = "local"`) – Výchozí lokální úložiště + vždy aktivní záchranná lokální kopie.
  - `GoogleDriveProvider.cs` (`key = "gdrive"`) – Ukládá JSON soubory do složky `MujVykaz` na Google Disku uživatele přes `wwwroot/js/googleDrive.js`.
  - `OneDriveProvider.cs` (`key = "onedrive"`) – Ukládá JSON soubory do složky `MujVykaz` na OneDrivu uživatele přes `wwwroot/js/oneDrive.js`.
- `Pages/Home.razor` – Hlavní obrazovka výkazu (ukotvený souhrn měsíce + rolovací tabulka s inline rozbalovací editací dne).
- `Pages/Settings.razor` – Osobní nastavení, výběr aktivní větve úložiště a JSON záloha/obnova.
- `Pages/Navod.razor` – Uživatelská nápověda.

## 3. Klíčová doménová pravidla (NEMĚNIT bez explicitního pokynu)
1. **Granularita dat:** Data jsou rozdělena na soubor nastavení (`settings.json`) a jednotlivé měsíce (`YYYY-MM.json`). Prázdné dny (bez bloků, bez poznámky a ve stavu `Draft`) se do JSONu neukládají.
2. **Automatické ukládání:** V `Home.razor` není tlačítko „Uložit den“. Každá změna v rozbaleném dni se ukládá okamžitě přes `@bind:after="AutoSaveSelectedDay"`.
3. **Průběžné saldo k dnešnímu dni:** Průběžné saldo v aktuálním měsíci se počítá striktně pro rozsah `1. den měsíce .. DateTime.Today`. Budoucí dny (např. předvyplněná dovolená nebo HO) nesmí ovlivňovat aktuální průběžné saldo.
4. **Váha stavů schvalování:** Stavy `Draft`, `Submitted` a `Approved` se všechny započítávají do odpracovaného/uznaného času. Pouze `Rejected` vrací `TimeSpan.Zero`. Stav `Approved` zamyká den (`WorkDay.IsLocked == true`).
5. **Výpočet oběda:** Automatický odečet oběda (`Settings.AutoLunchMinutes`) se uplatní pouze tehdy, když `Settings.EnableAutoLunch == true`, v daný den není ručně zadaný blok `EntryType.Break` a součet čistě pracovních bloků (`Office`, `HomeOffice`, `BusinessTrip`) přesáhne `Settings.AutoLunchAfterHours` (výchozí 6 h). Do bloků `Vacation` a `Doctor` se oběd neodečítá.
6. **České svátky:** Výpočet pracovního fondu automaticky odečítá víkendy, pevné české svátky i pohyblivé Velikonoce (Velký pátek a Velikonoční pondělí).
7. **NFC / URL akce:** Parametr `?event=toggle` na hlavní stránce (`Home.razor`) spustí `AttendanceService.ToggleClockInOutAsync()` a vyčistí URL přes `Nav.NavigateTo("/", replace: true)`.

## 4. Konvence pro budoucí úpravy
- Při přidávání nového úložiště (např. firemní REST API) implementovat rozhraní `IAttendanceStorage` a zaregistrovat ho v `Program.cs`. UI komponenty nesmí obsahovat přímou logiku ukládání.
- Při úpravě `AttendanceService.InitializeAsync()` zachovat `try-catch` kolem inicializace externích cloudových JS modulů, aby lokální režim fungoval i bez načtených externích skriptů.