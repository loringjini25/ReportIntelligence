using System.Security.Claims;
using ReportIntelligence.Application;
using ReportIntelligence.Data;

namespace ReportIntelligence.Web;

internal sealed class AuthenticatedWorkspaceIdentity(IHttpContextAccessor http, AiWorkerIdentity worker) : IWorkspaceIdentity
{
    public WorkspaceSubject? Subject
    {
        get
        {
            if (http.HttpContext is null) return worker.Subject;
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
