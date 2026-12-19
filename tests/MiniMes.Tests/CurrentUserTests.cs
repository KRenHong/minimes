using Microsoft.AspNetCore.Http;
using MiniMes.Web.Domain;
using MiniMes.Web.Services;

namespace MiniMes.Tests;

// R9: the role comes from a cookie that the user can edit, so only one exact value may give more
// rights than Operator.
public class CurrentUserTests
{
    [Fact]
    public void R9_NoCookie_IsOperator()
    {
        AssertIsOperator(CreateUser(cookieHeader: null));
    }

    [Fact]
    public void R9_EngineerCookie_IsEngineer()
    {
        var user = CreateUser("mes-role=Engineer");

        Assert.Equal(UserRole.Engineer, user.Role);
        Assert.Equal(new Actor("eng.tan", UserRole.Engineer, EventSource.Web), user.ToActor());
    }

    // The comparison is case-sensitive. The role switch always writes "Engineer".
    [Fact]
    public void R9_EngineerCookieInLowerCase_IsOperator()
    {
        AssertIsOperator(CreateUser("mes-role=engineer"));
    }

    // Equipment and Assistant are real roles, but never for a person in a browser.
    [Theory]
    [InlineData("Equipment")]
    [InlineData("Assistant")]
    [InlineData("Admin")]
    public void R9_AnyOtherRoleInTheCookie_IsOperator(string cookieValue)
    {
        AssertIsOperator(CreateUser($"mes-role={cookieValue}"));
    }

    private static void AssertIsOperator(CurrentUser user)
    {
        Assert.Equal(UserRole.Operator, user.Role);
        Assert.Equal(new Actor("op.lim", UserRole.Operator, EventSource.Web), user.ToActor());
    }

    // A request in memory, with the Cookie header that a browser would send.
    private static CurrentUser CreateUser(string? cookieHeader)
    {
        var context = new DefaultHttpContext();
        if (cookieHeader is not null)
        {
            context.Request.Headers.Cookie = cookieHeader;
        }

        return new CurrentUser(new HttpContextAccessor { HttpContext = context });
    }
}
