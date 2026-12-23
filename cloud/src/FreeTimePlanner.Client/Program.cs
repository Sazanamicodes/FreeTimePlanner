using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using FreeTimePlanner.Client;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(builder.Configuration["Supabase:Url"]!.TrimEnd('/') + "/") });

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<FreeTimePlanner.Client.Services.CloudStore>();
builder.Services.AddScoped<FreeTimePlanner.Client.Services.ICloudRecords>(sp => sp.GetRequiredService<FreeTimePlanner.Client.Services.CloudStore>());
builder.Services.AddScoped<FreeTimePlanner.Client.Services.PlannerService>();
builder.Services.AddScoped<FreeTimePlanner.Client.Services.GoalService>();
await builder.Build().RunAsync();
