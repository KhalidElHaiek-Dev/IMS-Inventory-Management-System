namespace InventoryMVC.ViewModels;

public abstract class PaginationViewModel
{
    public static readonly int[] AllowedPageSizes = [10, 25, 50];

    public int Page { get; set; } = 1;
    public int Limit { get; set; } = 10;
    public int TotalPages { get; set; }
    public int TotalRecords { get; set; }

    public int FirstRecord => TotalRecords == 0 ? 0 : ((Page - 1) * Limit) + 1;
    public int LastRecord => Math.Min(Page * Limit, TotalRecords);
    public IEnumerable<int> NumberedPages
    {
        get
        {
            if (TotalPages == 0)
                return [];

            var pages = new SortedSet<int> { 1, TotalPages };
            for (var page = Math.Max(1, Page - 2); page <= Math.Min(TotalPages, Page + 2); page++)
                pages.Add(page);
            return pages;
        }
    }

    public void SetPagination(int totalRecords, int requestedPage, int requestedLimit)
    {
        TotalRecords = totalRecords;
        Limit = AllowedPageSizes.Contains(requestedLimit) ? requestedLimit : 10;
        TotalPages = (int)Math.Ceiling((double)totalRecords / Limit);
        Page = Math.Clamp(requestedPage, 1, Math.Max(1, TotalPages));
    }
}
