using MoadianDesk.Core.Entities;
using Xunit;

namespace MoadianDesk.Tests.Finance;

public sealed class FinancialAllocationCapacityTests
{
    [Theory]
    [InlineData(AllocationSystemStatus.Confirmed, false, 600L)]
    [InlineData(AllocationSystemStatus.Pending, false, 600L)]
    [InlineData(AllocationSystemStatus.NoResponse, false, 600L)]
    [InlineData(AllocationSystemStatus.Rejected, false, 1_000L)]
    [InlineData(AllocationSystemStatus.Confirmed, true, 1_000L)]
    public void CalculateFreeAmount_ReservesOnlyActiveConfirmedOrAwaitingAllocations(
        AllocationSystemStatus status, bool isFinanciallyReversed, long expectedFreeAmount)
    {
        var allocation = new AllocationCapacityEntry(400, status, isFinanciallyReversed);

        var result = FinancialAllocationCapacity.CalculateFreeAmount(1_000,
            [allocation]);

        Assert.Equal(expectedFreeAmount, result);
    }

    [Fact]
    public void CalculateFreeAmount_CombinesReservationsAndReleasesRejectedAndReversedAmounts()
    {
        AllocationCapacityEntry[] allocations =
        [
            new(100, AllocationSystemStatus.Confirmed, false),
            new(200, AllocationSystemStatus.Pending, false),
            new(150, AllocationSystemStatus.NoResponse, false),
            new(250, AllocationSystemStatus.Rejected, false),
            new(100, AllocationSystemStatus.Confirmed, true)
        ];

        var result = FinancialAllocationCapacity.CalculateFreeAmount(1_000, allocations);

        Assert.Equal(550, result);
    }

    [Fact]
    public void CalculateFreeAmount_NeverReturnsNegativeCapacity()
    {
        AllocationCapacityEntry[] allocations =
        [
            new(700, AllocationSystemStatus.Confirmed, false),
            new(500, AllocationSystemStatus.Pending, false)
        ];

        var result = FinancialAllocationCapacity.CalculateFreeAmount(1_000, allocations);

        Assert.Equal(0, result);
    }
}
