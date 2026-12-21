using GuideAntsApi.Models;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.Notifications;

namespace GuideAntsApi.Endpoints;

public static class NotificationsEndpoints
{
    public static void MapNotificationsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/notifications")
            .WithTags("Notifications")
            .RequireAuthorization("RequireApprovedUser")
            .WithOpenApi();

        group.MapGet("/", async (
            ICurrentUserService currentUserService,
            INotificationQueryService service,
            CancellationToken ct) =>
        {
            var user = await currentUserService.GetCurrentUserAsync(ct);
            if (user == null) return Results.Unauthorized();
            return Results.Ok(await service.ListAsync(user.UserId, user.Role, ct));
        })
        .WithName("ListNotifications")
        .Produces<NotificationListResponse>(StatusCodes.Status200OK);

        group.MapPost("/opened", async (
            ICurrentUserService currentUserService,
            INotificationQueryService service,
            CancellationToken ct) =>
        {
            var user = await currentUserService.GetCurrentUserAsync(ct);
            if (user == null) return Results.Unauthorized();
            return Results.Ok(new NotificationOpenedResponse(await service.MarkOpenedAsync(user.UserId, ct)));
        })
        .WithName("MarkNotificationsOpened")
        .Produces<NotificationOpenedResponse>(StatusCodes.Status200OK);

        group.MapPost("/clear", async (
            ICurrentUserService currentUserService,
            INotificationQueryService service,
            CancellationToken ct) =>
        {
            var user = await currentUserService.GetCurrentUserAsync(ct);
            if (user == null) return Results.Unauthorized();
            await service.ClearAllAsync(user.UserId, ct);
            return Results.NoContent();
        })
        .WithName("ClearNotifications")
        .Produces(StatusCodes.Status204NoContent);

        group.MapPost("/{id:guid}/retry", async (
            Guid id,
            ICurrentUserService currentUserService,
            INotificationRetryService service,
            CancellationToken ct) =>
        {
            var user = await currentUserService.GetCurrentUserAsync(ct);
            if (user == null) return Results.Unauthorized();
            try
            {
                var result = await service.RetryAsync(id, user.UserId, user.Role, ct);
                return result == null ? Results.NotFound() : Results.Ok(result);
            }
            catch (NotificationNotRetryableException)
            {
                return Results.BadRequest(new { message = "This notification can't be retried." });
            }
        })
        .RequireAuthorization("RequireContributor")
        .WithName("RetryNotification")
        .Produces<NotificationRetryResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound);
    }
}
