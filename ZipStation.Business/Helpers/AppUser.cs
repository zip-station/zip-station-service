using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace ZipStation.Business.Helpers;

public interface IAppUser
{
    string? UserId { get; }
    string? Email { get; }
    bool IsAuthenticated { get; }
    string? JwtToken { get; }

    /// The personal access token behind this request (id + name), or null when the request
    /// isn't token-authenticated. Used to label bot-written content as "via token".
    PatContext? Pat { get; }
}

public record PatContext(string Id, string Name)
{
    public const string IdClaim = "pat_id";
    public const string NameClaim = "pat_name";

    public static PatContext? FromPrincipal(ClaimsPrincipal? user)
    {
        var id = user?.FindFirst(IdClaim)?.Value;
        if (string.IsNullOrEmpty(id)) return null;
        var name = user!.FindFirst(NameClaim)?.Value;
        return new PatContext(id, string.IsNullOrWhiteSpace(name) ? "API token" : name);
    }
}

public class AppUser : IAppUser
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public AppUser(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public string? UserId
    {
        get
        {
            try
            {
                return _httpContextAccessor.HttpContext?.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? _httpContextAccessor.HttpContext?.User?.FindFirst("user_id")?.Value;
            }
            catch { return null; }
        }
    }

    public string? Email
    {
        get
        {
            try
            {
                return _httpContextAccessor.HttpContext?.User?.FindFirst(ClaimTypes.Email)?.Value
                    ?? _httpContextAccessor.HttpContext?.User?.FindFirst("email")?.Value;
            }
            catch { return null; }
        }
    }

    public bool IsAuthenticated
    {
        get
        {
            try
            {
                return _httpContextAccessor.HttpContext?.User?.Identity?.IsAuthenticated ?? false;
            }
            catch { return false; }
        }
    }

    public PatContext? Pat
    {
        get
        {
            try { return PatContext.FromPrincipal(_httpContextAccessor.HttpContext?.User); }
            catch { return null; }
        }
    }

    public string? JwtToken
    {
        get
        {
            try
            {
                var authHeader = _httpContextAccessor.HttpContext?.Request?.Headers["Authorization"].FirstOrDefault();
                return authHeader?.Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase);
            }
            catch { return null; }
        }
    }
}
