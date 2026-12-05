using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;


public class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {

        var dbPath = Path.Combine(AppContext.BaseDirectory, "uchat.db");
        var connectionString = $"Data Source={dbPath}";

        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
        optionsBuilder.UseSqlite(connectionString);//потом поменять расположение

        return new ApplicationDbContext(optionsBuilder.Options);
    }
}