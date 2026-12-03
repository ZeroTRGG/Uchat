using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;


public class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
        optionsBuilder.UseSqlite("Data Source=uchat.db");

        return new ApplicationDbContext(optionsBuilder.Options);
    }
}