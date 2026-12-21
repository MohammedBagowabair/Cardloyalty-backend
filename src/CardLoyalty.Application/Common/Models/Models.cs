namespace CardLoyalty.Application.Common.Models;

/// <summary>
/// Uniform response envelope (same shape as CarMarketplace): code 0 = success.
/// </summary>
public class ApiResultModel<T>
{
    public int Code { get; set; }
    public string Message { get; set; } = "Success";
    public T? Content { get; set; }
    public object? Error { get; set; }

    public ApiResultModel() { }

    public ApiResultModel(T content)
    {
        Content = content;
    }

    public ApiResultModel(int code, string message, object? error = null)
    {
        Code = code;
        Message = message;
        Error = error;
    }
}

public static class ApiResult
{
    public static ApiResultModel<T> Ok<T>(T content) => new(content);
}

public class PagedList<T>
{
    public PagedList(List<T> items, int totalCount, int page, int pageSize)
    {
        Items = items;
        TotalCount = totalCount;
        Page = page;
        PageSize = pageSize;
    }

    public List<T> Items { get; }
    public int Page { get; }
    public int PageSize { get; }
    public int TotalCount { get; }
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
    public bool HasNextPage => Page * PageSize < TotalCount;
    public bool HasPreviousPage => Page > 1;
}

/// <summary>Bindable paging input with safe bounds.</summary>
public record PageRequest
{
    private int _page = 1;
    private int _pageSize = 20;

    public int Page
    {
        get => _page;
        init => _page = value < 1 ? 1 : value;
    }

    public int PageSize
    {
        get => _pageSize;
        init => _pageSize = value < 1 ? 20 : Math.Min(value, 100);
    }
}

public static class QueryableExtensions
{
    public static async Task<PagedList<T>> ToPagedListAsync<T>(
        this IQueryable<T> query, int page, int pageSize, CancellationToken ct)
    {
        page = page < 1 ? 1 : page;
        pageSize = pageSize < 1 ? 20 : Math.Min(pageSize, 100);
        var total = await query.CountAsync(ct);
        var items = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedList<T>(items, total, page, pageSize);
    }

    public static Task<PagedList<T>> ToPagedListAsync<T>(
        this IQueryable<T> query, PageRequest paging, CancellationToken ct) =>
        query.ToPagedListAsync(paging.Page, paging.PageSize, ct);
}
