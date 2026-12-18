using Doka.EntityFrameworkCore.SafeMigrations;
using Doka.EntityFrameworkCore.SafeMigrations.SqlServer;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

var b = new DbContextOptionsBuilder<AppDbContext>();
b.UseSqlServer(AppDbContext.Conn);
b.UseSqlServerSafeMigrations<AppDbContext>();
await using var c = new AppDbContext(b.Options);

var runner = c.GetService<ISafeMigrationRunner>();
var target = c.Database.GetMigrations().Last();
var options = new SafeMigrationRunOptions(instanceId: "pilot", targetMigrationId: target);

var preflight = await runner.AnalyzePendingMigrationsAsync(c, options, CancellationToken.None);
Console.WriteLine($"Status: {preflight.Status}");
Console.WriteLine(System.Text.Encoding.UTF8.GetString(SafeMigrationReportJson.SerializeToUtf8Bytes(preflight)));
