using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServicoPalavra.Application.Auth;
using ServicoPalavra.Domain.Entities;
using ServicoPalavra.Infrastructure.Persistence;

namespace ServicoPalavra.IntegrationTests;

internal static class PasswordResetWorkerTestSetup
{
    public static async Task SeedAndEnqueueAsync(IServiceProvider root, int count, string address, string name)
    {
        using var scope = root.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var queue = scope.ServiceProvider.GetRequiredService<IPasswordResetEmailQueue>();
        for (var index = 0; index < count; index++)
        {
            var email = index == 0 ? address : $"recipient-{index}@example.invalid";
            var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = email, Email = email, Nome = name };
            Assert.True((await users.CreateAsync(user)).Succeeded);
            await queue.RequestAsync(user.NormalizedEmail!, user.Id, user.SecurityStamp);
        }
    }
}
