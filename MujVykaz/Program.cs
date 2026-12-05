using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MujVykaz.Services;
using MujVykaz.Services.Storage;

namespace MujVykaz
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            var builder = WebAssemblyHostBuilder.CreateDefault(args);
            builder.RootComponents.Add<App>("#app");
            builder.RootComponents.Add<HeadOutlet>("head::after");

            builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
                        
            builder.Services.AddScoped<IAttendanceStorage, LocalStorageProvider>();
            builder.Services.AddScoped<IAttendanceStorage, GoogleDriveProvider>();
            builder.Services.AddScoped<IAttendanceStorage, OneDriveProvider>();
            builder.Services.AddScoped<AttendanceService>();

            builder.Services.AddScoped<ExcelExportService>();

            await builder.Build().RunAsync();
        }
    }
}
