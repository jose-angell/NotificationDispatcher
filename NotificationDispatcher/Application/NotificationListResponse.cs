namespace NotificationDispatcher.Application;

public record NotificationListResponse(
    IReadOnlyList<NotificationListItemResponse> Items,
    int Page,
    int PageSize,
    int TotalCount);
