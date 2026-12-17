using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using ZipStation.Business.Helpers;
using ZipStation.Models.Entities;
using Xunit;

namespace ZipStation.Tests;

public class PatContextTests
{
    private static ClaimsPrincipal Principal(params Claim[] claims) =>
        new(new ClaimsIdentity(claims, "test"));

    private sealed class Accessor(ClaimsPrincipal user) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = new DefaultHttpContext { User = user };
    }

    [Fact]
    public void FromPrincipal_TokenAuthenticated_ReturnsIdAndName()
    {
        var pat = PatContext.FromPrincipal(Principal(new Claim("pat_id", "pat1"), new Claim("pat_name", "Claude")));

        Assert.NotNull(pat);
        Assert.Equal("pat1", pat!.Id);
        Assert.Equal("Claude", pat.Name);
    }

    [Fact]
    public void FromPrincipal_FirebaseAuthenticated_ReturnsNull()
    {
        var pat = PatContext.FromPrincipal(Principal(new Claim("user_id", "fb1")));

        Assert.Null(pat);
    }

    [Fact]
    public void FromPrincipal_EmptyName_FallsBackToGenericLabel()
    {
        var pat = PatContext.FromPrincipal(Principal(new Claim("pat_id", "pat1"), new Claim("pat_name", "")));

        Assert.Equal("API token", pat!.Name);
    }

    [Fact]
    public void AppUser_Pat_ReadsClaimsFromCurrentRequest()
    {
        var viaToken = new AppUser(new Accessor(Principal(new Claim("pat_id", "pat1"), new Claim("pat_name", "Claude"))));
        var normal = new AppUser(new Accessor(Principal(new Claim("user_id", "fb1"))));
        var noContext = new AppUser(new Accessor(Principal()) { HttpContext = null });

        Assert.Equal("Claude", viaToken.Pat?.Name);
        Assert.Null(normal.Pat);
        Assert.Null(noContext.Pat);
    }

    [Fact]
    public void BuildInitialMessage_AgentAuthoredViaToken_CarriesTokenButKeepsUserAsAuthor()
    {
        var ticket = new Ticket { CompanyId = "c", ProjectId = "p" };
        var agent = new User { DisplayName = "Jordan Wagner", Email = "agent@company.com" };

        var message = ManualTicketHelper.BuildInitialMessage(ticket, "Task", null, agent, new PatContext("pat1", "Claude"));

        Assert.Equal("Claude", message.ViaTokenName);
        Assert.Equal("pat1", message.ViaTokenId);
        Assert.Equal("Jordan Wagner", message.AuthorName);
        Assert.Equal("agent@company.com", message.AuthorEmail);
        Assert.Equal(agent.Id, message.AuthorUserId);
    }

    [Fact]
    public void BuildInitialMessage_NormalLogin_HasNoToken()
    {
        var ticket = new Ticket { CompanyId = "c", ProjectId = "p" };
        var agent = new User { DisplayName = "Jordan Wagner" };

        var message = ManualTicketHelper.BuildInitialMessage(ticket, "Task", null, agent);

        Assert.Null(message.ViaTokenName);
        Assert.Null(message.ViaTokenId);
    }

    [Fact]
    public void BuildInitialMessage_CustomerAuthored_IgnoresToken()
    {
        var ticket = new Ticket { CompanyId = "c", ProjectId = "p", CustomerEmail = "viv@x.com", CustomerName = "Viv" };

        var message = ManualTicketHelper.BuildInitialMessage(ticket, "Hi", null, new User(), new PatContext("pat1", "Claude"));

        Assert.Null(message.ViaTokenName);
    }
}
