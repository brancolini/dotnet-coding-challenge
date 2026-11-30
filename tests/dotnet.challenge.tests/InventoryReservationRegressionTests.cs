using System.ComponentModel.DataAnnotations;
using dotnet.challenge.api.Controllers;
using dotnet.challenge.api.Models;
using dotnet.challenge.api.Services;
using dotnet.challenge.data.Cache;
using dotnet.challenge.data.Entities;
using Microsoft.AspNetCore.Mvc;

namespace dotnet.challenge.tests;

public class InventoryReservationRegressionTests
{
    [Fact]
    public async Task Confirm_IsIdempotent_AndDoesNotRestoreStock()
    {
        var (service, _, _) = NewService();
        var product = await service.CreateProductAsync("Widget", 5);
        var (_, reservation) = await service.TryReserveAsync(product.Id, 2, 60);

        (await service.ConfirmAsync(reservation!.Id)).Should().Be(ConfirmResult.Success);
        (await service.ConfirmAsync(reservation.Id)).Should().Be(ConfirmResult.AlreadyConfirmed);

        (await service.GetReservationAsync(reservation.Id))!.Status.Should().Be(ReservationStatus.Confirmed);
        (await service.GetProductAsync(product.Id))!.Stock.Should().Be(3);
    }

    [Fact]
    public async Task ConfirmedReservation_CanBeReleasedAndReturnsItsStockOnce()
    {
        var (service, _, _) = NewService();
        var product = await service.CreateProductAsync("Widget", 5);
        var (_, reservation) = await service.TryReserveAsync(product.Id, 2, 60);
        await service.ConfirmAsync(reservation!.Id);

        (await service.ReleaseAsync(reservation.Id)).Should().Be(ReleaseResult.Success);
        (await service.ReleaseAsync(reservation.Id)).Should().Be(ReleaseResult.AlreadyReleased);

        (await service.GetReservationAsync(reservation.Id))!.Status.Should().Be(ReservationStatus.Released);
        (await service.GetProductAsync(product.Id))!.Stock.Should().Be(5);
    }

    [Fact]
    public async Task Release_IsIdempotent_AndRestoresExactQuantityOnce()
    {
        var (service, _, _) = NewService();
        var product = await service.CreateProductAsync("Widget", 11);
        var (_, reservation) = await service.TryReserveAsync(product.Id, 4, 60);

        (await service.ReleaseAsync(reservation!.Id)).Should().Be(ReleaseResult.Success);
        (await service.ReleaseAsync(reservation.Id)).Should().Be(ReleaseResult.AlreadyReleased);

        (await service.GetReservationAsync(reservation.Id))!.Status.Should().Be(ReservationStatus.Released);
        (await service.GetProductAsync(product.Id))!.Stock.Should().Be(11);
    }

    [Fact]
    public async Task ConcurrentReleases_RestoreStockExactlyOnce()
    {
        var (service, _, _) = NewService();
        var product = await service.CreateProductAsync("Widget", 7);
        var (_, reservation) = await service.TryReserveAsync(product.Id, 3, 60);

        var results = await RunTogether(24, () => service.ReleaseAsync(reservation!.Id));

        results.Count(result => result == ReleaseResult.Success).Should().Be(1);
        results.Count(result => result == ReleaseResult.AlreadyReleased).Should().Be(23);
        (await service.GetProductAsync(product.Id))!.Stock.Should().Be(7);
        (await service.GetReservationAsync(reservation!.Id))!.Status.Should().Be(ReservationStatus.Released);
    }

    [Fact]
    public async Task ConcurrentReservations_NeverOversell()
    {
        var (service, _, _) = NewService();
        var product = await service.CreateProductAsync("Widget", 8);

        var results = await RunTogether(32, () => service.TryReserveAsync(product.Id, 1, 60));

        results.Count(result => result.Result == ReserveResult.Success).Should().Be(8);
        results.Count(result => result.Result == ReserveResult.InsufficientStock).Should().Be(24);
        (await service.GetProductAsync(product.Id))!.Stock.Should().Be(0);
    }

    [Fact]
    public async Task MutatingReturnedEntities_DoesNotChangeSharedInventoryState()
    {
        var (service, _, _) = NewService();
        var product = await service.CreateProductAsync("Widget", 5);
        product.Stock = 0;

        var (_, reservation) = await service.TryReserveAsync(product.Id, 2, 60);
        reservation!.Quantity = 50;
        reservation.Status = ReservationStatus.Released;

        var fetchedProduct = await service.GetProductAsync(product.Id);
        fetchedProduct!.Stock.Should().Be(3);
        fetchedProduct.Stock = 99;

        var fetchedReservation = await service.GetReservationAsync(reservation.Id);
        fetchedReservation!.Quantity.Should().Be(2);
        fetchedReservation.Status.Should().Be(ReservationStatus.Active);
        fetchedReservation.Status = ReservationStatus.Expired;

        (await service.GetProductAsync(product.Id))!.Stock.Should().Be(3);
        var finalReservation = await service.GetReservationAsync(reservation.Id);
        finalReservation!.Quantity.Should().Be(2);
        finalReservation.Status.Should().Be(ReservationStatus.Active);
    }

    [Fact]
    public async Task ConfirmRacingRelease_LeavesOneTerminalStateAndRestoresStockAtMostOnce()
    {
        var (service, _, _) = NewService();
        var product = await service.CreateProductAsync("Widget", 4);
        var (_, reservation) = await service.TryReserveAsync(product.Id, 2, 60);

        var outcomes = await RunConfirmAndReleaseTogether(
            () => service.ConfirmAsync(reservation!.Id),
            () => service.ReleaseAsync(reservation!.Id));

        outcomes.Confirm.Should().BeOneOf(ConfirmResult.Success, ConfirmResult.IllegalState);
        outcomes.Release.Should().Be(ReleaseResult.Success);

        var finalReservation = await service.GetReservationAsync(reservation!.Id);
        var finalProduct = await service.GetProductAsync(product.Id);
        finalReservation!.Status.Should().Be(ReservationStatus.Released);
        finalProduct!.Stock.Should().Be(4);
    }

    [Fact]
    public async Task SweepingExpiredReservations_RestoresEachActiveReservationOnce_AndGetsExposeState()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var (service, _, _) = NewService(timeProvider);
        var product = await service.CreateProductAsync("Widget", 10);
        var (_, first) = await service.TryReserveAsync(product.Id, 2, 60);
        var (_, second) = await service.TryReserveAsync(product.Id, 3, 60);
        var (_, confirmed) = await service.TryReserveAsync(product.Id, 1, 60);
        await service.ConfirmAsync(confirmed!.Id);

        timeProvider.Advance(TimeSpan.FromSeconds(60));

        var reservationGet = await new ReservationsController(service).GetReservation(first!.Id, CancellationToken.None);
        reservationGet.Should().BeOfType<OkObjectResult>()
            .Which.Value.Should().BeOfType<Reservation>().Subject.Status.Should().Be(ReservationStatus.Expired);
        var secondGet = await new ReservationsController(service).GetReservation(second!.Id, CancellationToken.None);
        secondGet.Should().BeOfType<OkObjectResult>()
            .Which.Value.Should().BeOfType<Reservation>().Subject.Status.Should().Be(ReservationStatus.Expired);
        (await service.GetReservationAsync(confirmed.Id))!.Status.Should().Be(ReservationStatus.Confirmed);

        var productGet = await new ProductsController(service).GetProduct(product.Id, CancellationToken.None);
        productGet.Should().BeOfType<OkObjectResult>()
            .Which.Value.Should().BeOfType<Product>().Subject.Stock.Should().Be(9);

        await service.SweepExpiredAsync();
        (await service.GetProductAsync(product.Id))!.Stock.Should().Be(9);
    }

    [Fact]
    public async Task ConfirmingExpiredReservationFails_AndDoesNotRestoreStockTwice()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var (service, _, _) = NewService(timeProvider);
        var product = await service.CreateProductAsync("Widget", 5);
        var (_, reservation) = await service.TryReserveAsync(product.Id, 2, 60);
        timeProvider.Advance(TimeSpan.FromSeconds(60));

        // Confirm itself must observe the elapsed deadline and reconcile expiry.
        // No sleep or background worker timing is involved.
        (await service.ConfirmAsync(reservation!.Id)).Should().Be(ConfirmResult.IllegalState);
        (await service.ReleaseAsync(reservation.Id)).Should().Be(ReleaseResult.AlreadyReleased);
        (await service.GetProductAsync(product.Id))!.Stock.Should().Be(5);
    }

    [Fact]
    public async Task UnknownReservationIds_ReturnNotFoundFromServiceAndController()
    {
        var (service, _, _) = NewService();
        var unknownId = Guid.NewGuid();

        (await service.ConfirmAsync(unknownId)).Should().Be(ConfirmResult.NotFound);
        (await service.ReleaseAsync(unknownId)).Should().Be(ReleaseResult.NotFound);

        (await new ReservationsController(service).GetReservation(unknownId, CancellationToken.None))
            .Should().BeOfType<NotFoundResult>();
    }

    [Fact]
    public async Task InsufficientStockUsesConflict_AndSuccessfulCreationHasLocationMetadata()
    {
        var (service, _, _) = NewService();
        var product = await service.CreateProductAsync("Widget", 1);
        var controller = new ReservationsController(service);

        var invalid = await controller.CreateReservation(new CreateReservationRequest
        {
            ProductId = product.Id,
            Quantity = 0,
            TtlSeconds = 60
        }, CancellationToken.None);
        invalid.Should().BeOfType<BadRequestObjectResult>();

        var missingProductId = await controller.CreateReservation(new CreateReservationRequest
        {
            Quantity = 1,
            TtlSeconds = 60
        }, CancellationToken.None);
        missingProductId.Should().BeOfType<BadRequestObjectResult>();

        var insufficient = await controller.CreateReservation(new CreateReservationRequest
        {
            ProductId = product.Id,
            Quantity = 2,
            TtlSeconds = 60
        }, CancellationToken.None);
        insufficient.Should().BeOfType<ConflictObjectResult>();

        var created = await controller.CreateReservation(new CreateReservationRequest
        {
            ProductId = product.Id,
            Quantity = 1,
            TtlSeconds = 60
        }, CancellationToken.None);
        var createdResult = created.Should().BeOfType<CreatedAtActionResult>().Subject;
        createdResult.StatusCode.Should().Be(201);
        createdResult.ActionName.Should().Be(nameof(ReservationsController.GetReservation));
        createdResult.RouteValues.Should().ContainKey("id");
    }

    [Fact]
    public void RequestModels_RejectInvalidSchemaValues()
    {
        Validate(new CreateReservationRequest
        {
            ProductId = Guid.NewGuid(),
            Quantity = 0,
            TtlSeconds = 0
        }).Should().BeFalse();

        Validate(new CreateReservationRequest
        {
            ProductId = Guid.NewGuid(),
            Quantity = 1,
            TtlSeconds = 3601
        }).Should().BeFalse();

        Validate(new CreateProductRequest { Name = new string('x', 129), Stock = -1 }).Should().BeFalse();
    }

    private static (InventoryService Service, SimpleObjectCache<Guid, Product> Products,
        SimpleObjectCache<Guid, Reservation> Reservations) NewService(TimeProvider? timeProvider = null)
    {
        var products = new SimpleObjectCache<Guid, Product>();
        var reservations = new SimpleObjectCache<Guid, Reservation>();
        return (new InventoryService(products, reservations, timeProvider), products, reservations);
    }

    private static bool Validate(object request)
    {
        var context = new ValidationContext(request);
        return Validator.TryValidateObject(request, context, new List<ValidationResult>(), validateAllProperties: true);
    }

    private static async Task<T[]> RunTogether<T>(int participantCount, Func<Task<T>> operation)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var tasks = Enumerable.Range(0, participantCount).Select(_ => Task.Run(async () =>
        {
            if (Interlocked.Increment(ref started) == participantCount)
            {
                start.SetResult();
            }

            await start.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return await operation();
        })).ToArray();

        return await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static async Task<(TConfirm Confirm, TRelease Release)> RunConfirmAndReleaseTogether<TConfirm, TRelease>(
        Func<Task<TConfirm>> first,
        Func<Task<TRelease>> second)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;

        async Task<T> Start<T>(Func<Task<T>> operation)
        {
            if (Interlocked.Increment(ref started) == 2)
            {
                start.SetResult();
            }

            await start.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return await operation();
        }

        var firstTask = Task.Run(() => Start(first));
        var secondTask = Task.Run(() => Start(second));
        await Task.WhenAll((Task)firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(10));
        return (await firstTask, await secondTask);
    }

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan duration) => _utcNow = _utcNow.Add(duration);
    }
}
