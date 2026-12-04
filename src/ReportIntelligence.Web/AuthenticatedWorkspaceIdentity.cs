using System.Security.Claims;
using ReportIntelligence.Application;

namespace ReportIntelligence.Web;

internal sealed class AuthenticatedWorkspaceIdentity(IHttpContextAccessor http) : IWorkspaceIdentity
{
    public WorkspaceSubject? Subject
    {
        get
        {
            var principal = http.HttpContext?.User;
            if (principal?.Identity?.IsAuthenticated != true
                || !Guid.TryParse(principal.FindFirstValue("tid"), out var tenant) || tenant == Guid.Empty
                || !Guid.TryParse(principal.FindFirstValue("oid"), out var actor) || actor == Guid.Empty)
            {
                return null;
            }

            return new(tenant, actor);
        }
    }
}