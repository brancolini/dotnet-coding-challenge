using dotnet.challenge.data.Cache;
using dotnet.challenge.data.Entities;

namespace dotnet.challenge.api.Services;

public class InventoryService : IInventoryService
{
    // One gate protects every inventory operation, including calls through separate services.
    private static readonly SemaphoreSlim StateGate = new(1, 1);

    private readonly ISimpleObjectCache<Guid, Product> _products;
    private readonly ISimpleObjectCache<Guid, Reservation> _reservations;
    private readonly TimeProvider _timeProvider;

    public InventoryService(
        ISimpleObjectCache<Guid, Product> products,
        ISimpleObjectCache<Guid, Reservation> reservations,
        TimeProvider? timeProvider = null)
    {
        _products = products;
        _reservations = reservations;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<Product> CreateProductAsync(
        string name, int stock, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(stock);

        await StateGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var product = new Product
            {
                Id = Guid.NewGuid(),
                Name = name,
                Stock = stock
            };
            await _products.AddAsync(product.Id, Copy(product));
            return Copy(product);
        }
        finally
        {
            StateGate.Release();
        }
    }

    public async Task<Product?> GetProductAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await StateGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ReconcileExpiredReservationsCoreAsync(UtcNow);
            var product = await _products.GetAsync(id);
            return product is null ? null : Copy(product);
        }
        finally
        {
            StateGate.Release();
        }
    }

    public async Task<(ReserveResult Result, Reservation? Reservation)> TryReserveAsync(
        Guid productId, int quantity, int ttlSeconds, CancellationToken cancellationToken = default)
    {
        await StateGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = UtcNow;
            await ReconcileExpiredReservationsCoreAsync(now);

            if (productId == Guid.Empty || quantity < 1 || ttlSeconds is < 1 or > 3600)
            {
                return (ReserveResult.InvalidRequest, null);
            }

            var product = await _products.GetAsync(productId);
            if (product is null)
            {
                return (ReserveResult.ProductNotFound, null);
            }

            if (product.Stock < quantity)
            {
                return (ReserveResult.InsufficientStock, null);
            }

            var reservation = new Reservation
            {
                Id = Guid.NewGuid(),
                ProductId = productId,
                Quantity = quantity,
                CreatedAt = now,
                ExpiresAt = now.AddSeconds(ttlSeconds),
                Status = ReservationStatus.Active
            };
            var updatedProduct = Copy(product);
            updatedProduct.Stock -= quantity;
            await _products.UpdateAsync(productId, updatedProduct);
            await _reservations.AddAsync(reservation.Id, Copy(reservation));

            return (ReserveResult.Success, Copy(reservation));
        }
        finally
        {
            StateGate.Release();
        }
    }

    public async Task<Reservation?> GetReservationAsync(
        Guid id, CancellationToken cancellationToken = default)
    {
        await StateGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ReconcileExpiredReservationsCoreAsync(UtcNow);
            var reservation = await _reservations.GetAsync(id);
            return reservation is null ? null : Copy(reservation);
        }
        finally
        {
            StateGate.Release();
        }
    }

    public async Task<ConfirmResult> ConfirmAsync(
        Guid reservationId, CancellationToken cancellationToken = default)
    {
        await StateGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ReconcileExpiredReservationsCoreAsync(UtcNow);

            var reservation = await _reservations.GetAsync(reservationId);
            if (reservation is null)
            {
                return ConfirmResult.NotFound;
            }

            if (reservation.Status == ReservationStatus.Confirmed)
            {
                return ConfirmResult.AlreadyConfirmed;
            }

            if (reservation.Status != ReservationStatus.Active)
            {
                return ConfirmResult.IllegalState;
            }

            var confirmed = Copy(reservation);
            confirmed.Status = ReservationStatus.Confirmed;
            await _reservations.UpdateAsync(reservationId, confirmed);
            return ConfirmResult.Success;
        }
        finally
        {
            StateGate.Release();
        }
    }

    public async Task<ReleaseResult> ReleaseAsync(
        Guid reservationId, CancellationToken cancellationToken = default)
    {
        await StateGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ReconcileExpiredReservationsCoreAsync(UtcNow);

            var reservation = await _reservations.GetAsync(reservationId);
            if (reservation is null)
            {
                return ReleaseResult.NotFound;
            }

            if (reservation.Status is ReservationStatus.Released or ReservationStatus.Expired)
            {
                return ReleaseResult.AlreadyReleased;
            }

            var product = await _products.GetAsync(reservation.ProductId);
            if (product is null)
            {
                return ReleaseResult.IllegalState;
            }

            var restoredProduct = Copy(product);
            restoredProduct.Stock = checked(restoredProduct.Stock + reservation.Quantity);
            var released = Copy(reservation);
            released.Status = ReservationStatus.Released;
            await _products.UpdateAsync(restoredProduct.Id, restoredProduct);
            await _reservations.UpdateAsync(released.Id, released);
            return ReleaseResult.Success;
        }
        finally
        {
            StateGate.Release();
        }
    }

    public async Task SweepExpiredAsync(CancellationToken cancellationToken = default)
    {
        await StateGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ReconcileExpiredReservationsCoreAsync(UtcNow);
        }
        finally
        {
            StateGate.Release();
        }
    }

    /// <summary>
    /// True if the reservation has reached or passed its expiry time.
    /// </summary>
    public static bool IsExpired(Reservation reservation)
    {
        return IsExpired(reservation, DateTime.UtcNow);
    }

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    private static bool IsExpired(Reservation reservation, DateTime utcNow)
    {
        return reservation.ExpiresAt <= utcNow;
    }

    // Must only be called while StateGate is held.
    private async Task ReconcileExpiredReservationsCoreAsync(DateTime utcNow)
    {
        var reservations = await _reservations.GetAllAsync();
        foreach (var reservation in reservations)
        {
            if (reservation.Status != ReservationStatus.Active || !IsExpired(reservation, utcNow))
            {
                continue;
            }

            var product = await _products.GetAsync(reservation.ProductId);
            if (product is not null)
            {
                var restoredProduct = Copy(product);
                restoredProduct.Stock = checked(restoredProduct.Stock + reservation.Quantity);
                await _products.UpdateAsync(restoredProduct.Id, restoredProduct);
            }

            var expired = Copy(reservation);
            expired.Status = ReservationStatus.Expired;
            await _reservations.UpdateAsync(expired.Id, expired);
        }
    }

    private static Product Copy(Product product) => new()
    {
        Id = product.Id,
        Name = product.Name,
        Stock = product.Stock
    };

    private static Reservation Copy(Reservation reservation) => new()
    {
        Id = reservation.Id,
        ProductId = reservation.ProductId,
        Quantity = reservation.Quantity,
        CreatedAt = reservation.CreatedAt,
        ExpiresAt = reservation.ExpiresAt,
        Status = reservation.Status
    };
}
