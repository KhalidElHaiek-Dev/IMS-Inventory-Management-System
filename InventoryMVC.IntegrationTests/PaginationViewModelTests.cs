using InventoryMVC.ViewModels;
using Xunit;

namespace InventoryMVC.IntegrationTests;

public sealed class PaginationViewModelTests
{
    [Fact]
    public void LargeResultSet_UsesCompactWindowAndCorrectRange()
    {
        var model = new ProductDisplayViewModel();

        model.SetPagination(totalRecords: 237, requestedPage: 12, requestedLimit: 10);

        Assert.Equal(24, model.TotalPages);
        Assert.Equal(111, model.FirstRecord);
        Assert.Equal(120, model.LastRecord);
        Assert.Equal([1, 10, 11, 12, 13, 14, 24], model.NumberedPages);
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(25, 25)]
    [InlineData(50, 50)]
    [InlineData(3, 10)]
    [InlineData(100, 10)]
    public void PageSize_IsRestrictedToSupportedOptions(int requested, int expected)
    {
        var model = new ProductDisplayViewModel();

        model.SetPagination(totalRecords: 101, requestedPage: 1, requestedLimit: requested);

        Assert.Equal(expected, model.Limit);
    }

    [Theory]
    [InlineData(-5, 1)]
    [InlineData(0, 1)]
    [InlineData(99, 3)]
    public void Page_IsClampedToAvailableRange(int requested, int expected)
    {
        var model = new ProductDisplayViewModel();

        model.SetPagination(totalRecords: 21, requestedPage: requested, requestedLimit: 10);

        Assert.Equal(expected, model.Page);
    }
}
