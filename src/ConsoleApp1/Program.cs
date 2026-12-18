using Microsoft.EntityFrameworkCore;
using MigrationTester;

var options = new MigrationTestOptions
{
    CreateContext = () => new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlServer($"Server=127.0.0.1,1433;User Id=sa;Password={DevDatabase.SaPassword()};TrustServerCertificate=True")
        .Options)
};

var report = await MigrationTestRunner.RunAllAsync(options);
Console.WriteLine(report);

try { report.ThrowIfFailed(); Console.WriteLine("RESULT: PASSED"); }
catch (MigrationTestException) { Console.WriteLine("RESULT: FAILED"); Environment.ExitCode = 1; }
