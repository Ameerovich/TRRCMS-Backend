using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TRRCMS.Domain.Entities;
using TRRCMS.Infrastructure.Auditing;
using TRRCMS.Infrastructure.Persistence;
using TRRCMS.Infrastructure.Services;

namespace TRRCMS.Tests.Audit;

/// <summary>The services of one API request, wired as in production.</summary>
internal sealed class AuditScope : IAsyncDisposable
{
    public static readonly Guid UserId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    public ApplicationDbContext Db { get; }
    public AuditRequestContext Context { get; }
    public AuditService Service { get; }
    public CurrentUserService CurrentUser { get; }

    public AuditScope(bool signedIn = true, Guid? userId = null)
    {
        var http = new HttpContextAccessor { HttpContext = null };
        if (signedIn)
        {
            http.HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new System.Security.Claims.Claim(ClaimTypes.NameIdentifier, (userId ?? UserId).ToString()),
                    new System.Security.Claims.Claim(ClaimTypes.Name, "clerk"),
                    new System.Security.Claims.Claim(ClaimTypes.Role, "OfficeClerk"),
                    new System.Security.Claims.Claim("full_name_arabic", "موظف المكتب"),
                    new System.Security.Claims.Claim("device_id", "PC-7")
                }, "test"))
            };
        }

        Context = new AuditRequestContext(http);
        Db = new ApplicationDbContext(
            TestDatabase.Options().AddInterceptors(new AuditCaptureInterceptor(Context)).Options);
        CurrentUser = new CurrentUserService(http, Db);
        Service = new AuditService(Db, CurrentUser, Context, NullLogger<AuditService>.Instance);
    }

    public static async Task<List<AuditLog>> EntriesOf(Guid entityId)
    {
        await using var db = new ApplicationDbContext(TestDatabase.Options().Options);
        return await db.AuditLogs.Where(a => a.EntityId == entityId).OrderBy(a => a.AuditLogNumber).ToListAsync();
    }

    public ValueTask DisposeAsync() => Db.DisposeAsync();
}
