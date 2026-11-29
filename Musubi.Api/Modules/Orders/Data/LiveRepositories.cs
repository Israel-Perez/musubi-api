using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Musubi.Api.Platform.Realtime;

namespace Musubi.Api.Modules.Orders.Data;

/// <summary>
/// SCRUM-130: cada escritura de un pedido (crear, pago, aceptar, transferencia, codigo, "Ya llegué", entrega,
/// cancelar) avisa en tiempo real a quien compra y a quien vende, desde un solo lugar: ningun servicio se puede
/// olvidar. Las lecturas pasan directo. La app vuelve a pedir el pedido con su sesion (el aviso no lleva datos).
/// </summary>
/// <param name="inner">El repositorio real (Mongo o en memoria).</param>
/// <param name="live">Los avisos en tiempo real.</param>
internal sealed class LiveOrderRepository(IOrderRepository inner, ILiveUpdates live) : IOrderRepository
{
    /// <inheritdoc />
    public Task<int> NextNumberAsync(string communityId, CancellationToken cancellationToken) => inner.NextNumberAsync(communityId, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> TryInsertAsync(OrderDocument order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        var inserted = await inner.TryInsertAsync(order, cancellationToken).ConfigureAwait(false);
        if (inserted)
        {
            await ChangedAsync(order, cancellationToken).ConfigureAwait(false);
        }

        return inserted;
    }

    /// <inheritdoc />
    public Task<OrderDocument?> FindByIdAsync(string id, CancellationToken cancellationToken) => inner.FindByIdAsync(id, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindByConversationAsync(string conversationId, int limit, CancellationToken cancellationToken) =>
        inner.FindByConversationAsync(conversationId, limit, cancellationToken);

    /// <inheritdoc />
    public Task<OrderDocument?> SetPaymentAsync(string id, string buyerId, string method, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.SetPaymentAsync(id, buyerId, method, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<OrderDocument?> AcceptAsync(string id, string sellerId, DateTime now, string deliveryCode, CancellationToken cancellationToken) =>
        AfterAsync(inner.AcceptAsync(id, sellerId, now, deliveryCode, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<OrderDocument?> ReportTransferAsync(string id, string buyerId, string reference, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.ReportTransferAsync(id, buyerId, reference, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<OrderDocument?> MarkTransferNotReceivedAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.MarkTransferNotReceivedAsync(id, sellerId, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<OrderDocument?> ConfirmTransferAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.ConfirmTransferAsync(id, sellerId, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<OrderDocument?> UseCodeAttemptAsync(string id, string sellerId, int maxAttempts, CancellationToken cancellationToken) =>
        inner.UseCodeAttemptAsync(id, sellerId, maxAttempts, cancellationToken);

    /// <inheritdoc />
    public Task<OrderDocument?> CompleteWithCodeAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.CompleteWithCodeAsync(id, sellerId, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindTransfersToRemindAsync(DateTime reportedBefore, int limit, CancellationToken cancellationToken) =>
        inner.FindTransfersToRemindAsync(reportedBefore, limit, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindDeliveriesBetweenAsync(DateTime after, DateTime until, int limit, CancellationToken cancellationToken) =>
        inner.FindDeliveriesBetweenAsync(after, until, limit, cancellationToken);

    /// <inheritdoc />
    public Task<OrderDocument?> MarkArrivedAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.MarkArrivedAsync(id, userId, role, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<OrderDocument?> CancelAsync(string id, string userId, string role, string reason, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.CancelAsync(id, userId, role, reason, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<OrderDocument?> ConfirmHandoverAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.ConfirmHandoverAsync(id, userId, role, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<OrderDocument?> CompleteAsync(string id, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.CompleteAsync(id, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindConfirmedByUserAsync(string userId, CancellationToken cancellationToken) =>
        inner.FindConfirmedByUserAsync(userId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindCompletedByCommunityAsync(string communityId, int limit, CancellationToken cancellationToken) =>
        inner.FindCompletedByCommunityAsync(communityId, limit, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> MarkRatedAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken)
    {
        var rated = await inner.MarkRatedAsync(id, userId, role, now, cancellationToken).ConfigureAwait(false);
        if (rated && await inner.FindByIdAsync(id, cancellationToken).ConfigureAwait(false) is { } order)
        {
            await ChangedAsync(order, cancellationToken).ConfigureAwait(false);
        }

        return rated;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindByBuyerAsync(
        string buyerId,
        IReadOnlyList<string>? statuses,
        string? beforeId,
        int limit,
        CancellationToken cancellationToken) =>
        inner.FindByBuyerAsync(buyerId, statuses, beforeId, limit, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindSalesAsync(string sellerId, string? beforeId, int limit, CancellationToken cancellationToken) =>
        inner.FindSalesAsync(sellerId, beforeId, limit, cancellationToken);

    /// <inheritdoc />
    public Task<(long Count, long TotalCents)> SalesSummaryAsync(string sellerId, CancellationToken cancellationToken) =>
        inner.SalesSummaryAsync(sellerId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyCollection<string>> SoldProductIdsAsync(string sellerId, CancellationToken cancellationToken) =>
        inner.SoldProductIdsAsync(sellerId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, long>> CountByBuyerAsync(string buyerId, CancellationToken cancellationToken) =>
        inner.CountByBuyerAsync(buyerId, cancellationToken);

    /// <inheritdoc />
    public Task<bool> HasOpenForProductAsync(string productId, CancellationToken cancellationToken) =>
        inner.HasOpenForProductAsync(productId, cancellationToken);

    /// <inheritdoc />
    public Task<(long AsBuyer, long AsSeller)> CountOpenByUserAsync(string userId, CancellationToken cancellationToken) =>
        inner.CountOpenByUserAsync(userId, cancellationToken);

    /// <inheritdoc />
    public Task<long> ReleaseAccountAsync(string userId, string replacementName, DateTime now, CancellationToken cancellationToken) =>
        inner.ReleaseAccountAsync(userId, replacementName, now, cancellationToken);

    /// <inheritdoc />
    public Task<OrderUsage> UsageAsync(string communityId, DateTime from, DateTime to, CancellationToken cancellationToken) =>
        inner.UsageAsync(communityId, from, to, cancellationToken);

    /// <inheritdoc />
    public Task<long> CountConversationsWithOrdersAsync(IReadOnlyCollection<string> conversationIds, CancellationToken cancellationToken) =>
        inner.CountConversationsWithOrdersAsync(conversationIds, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<(string ProductId, DateTime CompletedAt)>> CompletedForProductsAsync(IReadOnlyCollection<string> productIds, CancellationToken cancellationToken) =>
        inner.CompletedForProductsAsync(productIds, cancellationToken);

    private async Task<OrderDocument?> AfterAsync(Task<OrderDocument?> write, CancellationToken cancellationToken)
    {
        var order = await write.ConfigureAwait(false);
        if (order is not null)
        {
            await ChangedAsync(order, cancellationToken).ConfigureAwait(false);
        }

        return order;
    }

    private Task ChangedAsync(OrderDocument order, CancellationToken cancellationToken) =>
        live.ChangedAsync([order.BuyerId, order.SellerId], new LiveChange(LiveChangeTypes.Order, order.Id, order.ConversationId), cancellationToken);
}

/// <summary>SCRUM-130: como <see cref="LiveOrderRepository"/>, para los apartados (HU-52).</summary>
/// <param name="inner">El repositorio real.</param>
/// <param name="live">Los avisos en tiempo real.</param>
internal sealed class LiveReservationRepository(IReservationRepository inner, ILiveUpdates live) : IReservationRepository
{
    /// <inheritdoc />
    public Task<int> NextNumberAsync(string communityId, CancellationToken cancellationToken) => inner.NextNumberAsync(communityId, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> TryInsertAsync(ReservationDocument reservation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        var inserted = await inner.TryInsertAsync(reservation, cancellationToken).ConfigureAwait(false);
        if (inserted)
        {
            await ChangedAsync(reservation, cancellationToken).ConfigureAwait(false);
        }

        return inserted;
    }

    /// <inheritdoc />
    public Task<ReservationDocument?> FindByIdAsync(string id, CancellationToken cancellationToken) => inner.FindByIdAsync(id, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ReservationDocument>> FindByUserAsync(string userId, bool asSeller, int limit, CancellationToken cancellationToken) =>
        inner.FindByUserAsync(userId, asSeller, limit, cancellationToken);

    /// <inheritdoc />
    public Task<(long Bought, long Sold)> CountByUserAsync(string userId, CancellationToken cancellationToken) =>
        inner.CountByUserAsync(userId, cancellationToken);

    /// <inheritdoc />
    public Task<ReservationDocument?> UseAttemptAsync(string id, string sellerId, int maxAttempts, CancellationToken cancellationToken) =>
        inner.UseAttemptAsync(id, sellerId, maxAttempts, cancellationToken);

    /// <inheritdoc />
    public Task<ReservationDocument?> MarkVerifiedAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.MarkVerifiedAsync(id, sellerId, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<ReservationDocument?> MarkCollectedAsync(string id, string sellerId, string orderId, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.MarkCollectedAsync(id, sellerId, orderId, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<ReservationDocument?> CancelAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken) =>
        AfterAsync(inner.CancelAsync(id, userId, role, now, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ReservationDocument>> FindExpiredAsync(DateTime now, int limit, CancellationToken cancellationToken) =>
        inner.FindExpiredAsync(now, limit, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> MarkExpiredAsync(string id, DateTime now, CancellationToken cancellationToken)
    {
        var expired = await inner.MarkExpiredAsync(id, now, cancellationToken).ConfigureAwait(false);
        if (expired && await inner.FindByIdAsync(id, cancellationToken).ConfigureAwait(false) is { } reservation)
        {
            await ChangedAsync(reservation, cancellationToken).ConfigureAwait(false);
        }

        return expired;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ReservationDocument>> FindActiveByUserAsync(string userId, CancellationToken cancellationToken) =>
        inner.FindActiveByUserAsync(userId, cancellationToken);

    private async Task<ReservationDocument?> AfterAsync(Task<ReservationDocument?> write, CancellationToken cancellationToken)
    {
        var reservation = await write.ConfigureAwait(false);
        if (reservation is not null)
        {
            await ChangedAsync(reservation, cancellationToken).ConfigureAwait(false);
        }

        return reservation;
    }

    private Task ChangedAsync(ReservationDocument reservation, CancellationToken cancellationToken) =>
        live.ChangedAsync(
            [reservation.BuyerId, reservation.SellerId],
            new LiveChange(LiveChangeTypes.Reservation, reservation.Id, reservation.ConversationId),
            cancellationToken);
}
