using Microsoft.AspNetCore.SignalR;

namespace AcademyApi.Infrastructure.Realtime;

/// <summary>
/// Broadcast-only hub: clients never invoke methods on it. The server pushes a
/// <c>dataChanged(topic, action, actorId, actorName)</c> event after every successful mutating
/// request (see the middleware in Program.cs): <c>topic</c> is the first /api path segment
/// ("trainees", "expenses", …), <c>action</c> the verb ("create" / "withdraw" / …), and the actor
/// fields identify who did it so clients can skip self-notifications. Clients re-fetch whatever
/// the topic feeds and show a quiet team notification for other users' changes.
/// </summary>
public class AcademyHub : Hub;
