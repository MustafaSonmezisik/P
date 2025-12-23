using System.Reflection;
using Hangfire;
using Hangfire.InMemory;
using PostOra.Api;
using PostOra.Core.Interfaces;
using PostOra.Infrastructure.Services;

// ReflectionTypeLoadException detaylı hata yakalama
AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
{
    if (e.ExceptionObject is ReflectionTypeLoadException rtle)
    {
        Console.WriteLine("=== ReflectionTypeLoadException Details ===");
        foreach (var loaderException in rtle.LoaderExceptions)
        {
            Console.WriteLine($"Loader Exception: {loaderException?.Message}");
        }
    }
    Console.WriteLine($"Unhandled Exception: {e.ExceptionObject}");
};

try
{
var builder = WebApplication.CreateBuilder(args);

// Windows Service desteği
builder.Host.UseWindowsService(options =>
{
    options.ServiceName = "PostOra Migration Service";
});

// Add services to the container.
builder.Services.AddControllers();

// SignalR
builder.Services.AddSignalR();

// Hangfire
builder.Services.AddHangfire(configuration => configuration
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UseInMemoryStorage());

builder.Services.AddHangfireServer(options =>
{
    options.WorkerCount = Environment.ProcessorCount * 2;
});

// CORS
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
    
    options.AddPolicy("AllowSignalR", policy =>
    {
        policy.WithOrigins("http://localhost:3000", "http://localhost:5173", "http://localhost:5000")
              .AllowAnyMethod()
              .AllowAnyHeader()
              .AllowCredentials();
    });
});

// Register services
builder.Services.AddSingleton<ITypeConverter, TypeConverter>();
builder.Services.AddSingleton<IOracleService, OracleService>();
builder.Services.AddSingleton<IPostgresService, PostgresService>();
builder.Services.AddSingleton<IMigrationJobStore, FileBasedMigrationJobStore>(); // JSON dosya tabanlı kalıcı storage
builder.Services.AddSingleton<IMigrationProgressReporter, SignalRProgressReporter>();
builder.Services.AddSingleton<IErrorLogService, ErrorLogService>();
builder.Services.AddSingleton<IEtlEngine, EtlEngine>();

// Logging - Console + File
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.SetMinimumLevel(LogLevel.Information);

// File Logging için log klasörü oluştur
var logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
if (!Directory.Exists(logPath))
{
    Directory.CreateDirectory(logPath);
}

// Simple File Logger Provider
builder.Logging.AddProvider(new FileLoggerProvider(logPath));

var app = builder.Build();

// Configure the HTTP request pipeline.

app.UseCors("AllowAll");

app.UseAuthorization();

app.MapControllers();
app.MapHub<MigrationHub>("/hubs/migration");
app.MapHangfireDashboard("/hangfire");

// Static files for frontend
app.UseDefaultFiles();
app.UseStaticFiles();

// Fallback to index.html for SPA routing
app.MapFallbackToFile("index.html");

Console.WriteLine(@"
╔═══════════════════════════════════════════════════════════════════╗
║                                                                   ║
║   ██████╗  ██████╗ ███████╗████████╗ ██████╗ ██████╗  █████╗     ║
║   ██╔══██╗██╔═══██╗██╔════╝╚══██╔══╝██╔═══██╗██╔══██╗██╔══██╗    ║
║   ██████╔╝██║   ██║███████╗   ██║   ██║   ██║██████╔╝███████║    ║
║   ██╔═══╝ ██║   ██║╚════██║   ██║   ██║   ██║██╔══██╗██╔══██║    ║
║   ██║     ╚██████╔╝███████║   ██║   ╚██████╔╝██║  ██║██║  ██║    ║
║   ╚═╝      ╚═════╝ ╚══════╝   ╚═╝    ╚═════╝ ╚═╝  ╚═╝╚═╝  ╚═╝    ║
║                                                                   ║
║   Oracle to PostgreSQL Migration Tool                             ║
║                                                                   ║
╚═══════════════════════════════════════════════════════════════════╝
");

Console.WriteLine($"🚀 API Server started at: http://localhost:5000");
Console.WriteLine($"📈 Hangfire Dashboard: http://localhost:5000/hangfire");
Console.WriteLine($"🔌 SignalR Hub: http://localhost:5000/hubs/migration");

app.Run();
}
catch (ReflectionTypeLoadException ex)
{
    Console.WriteLine("=== ReflectionTypeLoadException ===");
    Console.WriteLine($"Message: {ex.Message}");
    Console.WriteLine("\nLoader Exceptions:");
    foreach (var loaderEx in ex.LoaderExceptions ?? Array.Empty<Exception>())
    {
        Console.WriteLine($"  - {loaderEx?.Message}");
        if (loaderEx is System.IO.FileNotFoundException fnf)
        {
            Console.WriteLine($"    File: {fnf.FileName}");
        }
    }
}
catch (Exception ex)
{
    Console.WriteLine($"=== Startup Error ===");
    Console.WriteLine($"Type: {ex.GetType().Name}");
    Console.WriteLine($"Message: {ex.Message}");
    Console.WriteLine($"StackTrace: {ex.StackTrace}");
    if (ex.InnerException != null)
    {
        Console.WriteLine($"\nInner Exception: {ex.InnerException.Message}");
    }
}
