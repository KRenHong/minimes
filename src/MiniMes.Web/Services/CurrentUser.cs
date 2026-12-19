using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// The person using the web pages. There is no login in this demo: the role is a cookie that the
// switch in the page header sets.
public class CurrentUser(IHttpContextAccessor httpContextAccessor)
{
    public const string RoleCookie = "mes-role";

    // Only the exact text "Engineer" counts. No cookie, or any other text, means Operator, so
    // nobody can become Equipment or Assistant by editing the cookie.
    public UserRole Role =>
        httpContextAccessor.HttpContext?.Request.Cookies[RoleCookie] == nameof(UserRole.Engineer)
            ? UserRole.Engineer
            : UserRole.Operator;

    public string UserName => Role == UserRole.Engineer ? "eng.tan" : "op.lim";

    public Actor ToActor()
    {
        return new Actor(UserName, Role, EventSource.Web);
    }
}
