using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Musubi.Api.Modules.Auth;
using Musubi.Api.Modules.Listings;
using Musubi.Api.Modules.Orders.Data;
using Musubi.Api.Platform.Data;
using Musubi.Api.Platform.Realtime;

namespace Musubi.Api.Modules.Orders;

/// <summary>Registro DI del modulo M-08 (Pedidos, pagos y entregas).</summary>
internal static class OrdersModuleServiceCollectionExtensions
{
    /// <summary>Registra los repositorios (Mongo o en memoria, lazy), el servicio, RN-07 y el borrado de la cuenta.</summary>
    /// <param name="services">La coleccion de servicios.</param>
    public static void AddOrdersModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var orders = new InMemoryOrderRepository();
        // SCRUM-130: cada escritura avisa en tiempo real a las dos partes (LiveOrderRepository).
        services.AddSingleton<IOrderRepository>(provider => new LiveOrderRepository(
            MongoServiceCollectionExtensions.UseInMemory(provider)
                ? orders
                : new MongoOrderRepository(provider.GetRequiredService<IMongoDatabase>()),
            provider.GetRequiredService<ILiveUpdates>()));
        var points = new InMemoryMeetingPointRepository();
        services.AddSingleton<IMeetingPointRepository>(provider => MongoServiceCollectionExtensions.UseInMemory(provider)
            ? points
            : new MongoMeetingPointRepository(provider.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<OrderService>();
        // HU-42: los indicadores de uso de este modulo para M-14.
        services.AddSingleton<IOrderIndicators, OrderIndicators>();
        services.AddSingleton<OrderLifecycleService>();
        services.AddSingleton<IOpenOrders, OpenOrders>();
        services.AddSingleton<ISoldPrices, SoldPrices>();
        services.AddSingleton<IOrderRatingGate, OrderRatingGate>();
        services.AddSingleton<IMeetingPointDirectory, MeetingPointDirectory>();
        services.AddSingleton<IAccountDataEraser, OrderAccountEraser>();
        // SCRUM-130: con compras, ventas o apartados en curso no se elimina la cuenta.
        services.AddSingleton<IAccountDeletionGuard, OrderDeletionGuard>();

        // HU-62: "Ya llegue" y el recordatorio una hora antes de la entrega.
        services.AddSingleton<OrderArrivalService>();
        services.AddSingleton<DeliveryReminderJob>();
        services.AddHostedService<DeliveryReminderWorker>();

        // HU-55: la cuenta para recibir pagos (CLABE cifrada) y el pago por transferencia o con codigo de entrega.
        services.AddOptions<PaymentsOptions>().BindConfiguration(PaymentsOptions.Section);
        var payoutAccounts = new InMemoryPayoutAccountRepository();
        services.AddSingleton<IPayoutAccountRepository>(provider => MongoServiceCollectionExtensions.UseInMemory(provider)
            ? payoutAccounts
            : new MongoPayoutAccountRepository(provider.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<ClabeProtector>();
        services.AddSingleton<PayoutService>();
        services.AddSingleton<IPayoutDirectory>(provider => provider.GetRequiredService<PayoutService>());
        services.AddSingleton<OrderPaymentService>();
        services.AddSingleton<TransferReminderJob>();
        services.AddHostedService<TransferReminderWorker>();
        services.AddSingleton<IAccountDataEraser, PayoutAccountEraser>();

        // HU-52: apartados de 24 h (uno activo a la vez) y su vencimiento.
        var reservations = new InMemoryReservationRepository();
        services.AddSingleton<IReservationRepository>(provider => new LiveReservationRepository(
            MongoServiceCollectionExtensions.UseInMemory(provider)
                ? reservations
                : new MongoReservationRepository(provider.GetRequiredService<IMongoDatabase>()),
            provider.GetRequiredService<ILiveUpdates>()));
        services.AddSingleton<ReservationService>();
        services.AddSingleton<ReservationExpiryJob>();
        services.AddHostedService<ReservationExpiryWorker>();
        services.AddSingleton<IAccountDataEraser, ReservationAccountEraser>();
    }
}

/// <summary>
/// Contrato publico de M-08 para los demas modulos (Modules/README: un modulo no lee las colecciones de otro).
/// Lo usan las publicaciones (RN-07: no se elimina una con pedidos abiertos).
/// </summary>
internal interface IOpenOrders
{
    /// <summary>Si una publicacion tiene pedidos pendientes o confirmados.</summary>
    /// <param name="productId">La publicacion.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns><c>true</c> si tiene.</returns>
    Task<bool> ForProductAsync(string productId, CancellationToken cancellationToken);

    /// <summary>Si una conversacion ya tiene un pedido pendiente o confirmado (HU-34: ya no se resume el acuerdo).</summary>
    /// <param name="conversationId">La conversacion.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns><c>true</c> si tiene.</returns>
    Task<bool> ForConversationAsync(string conversationId, CancellationToken cancellationToken);

    /// <summary>
    /// Las publicaciones de quien vende que ya se vendieron por un pedido completado (HU-26): en "Vendidos" salen como
    /// venta, no otra vez como publicacion vendida.
    /// </summary>
    /// <param name="sellerId">Quien vende.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los ids.</returns>
    Task<IReadOnlyCollection<string>> SoldProductIdsAsync(string sellerId, CancellationToken cancellationToken);
}

/// <summary>Implementacion sobre el repositorio de pedidos.</summary>
internal sealed class OpenOrders(IOrderRepository orders) : IOpenOrders
{
    /// <inheritdoc />
    public Task<bool> ForProductAsync(string productId, CancellationToken cancellationToken) =>
        orders.HasOpenForProductAsync(productId, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> ForConversationAsync(string conversationId, CancellationToken cancellationToken) =>
        (await orders.FindByConversationAsync(conversationId, OrderService.MaxPerConversation, cancellationToken).ConfigureAwait(false))
            .Any(o => OrderStatuses.Open.Contains(o.Status));

    /// <inheritdoc />
    public Task<IReadOnlyCollection<string>> SoldProductIdsAsync(string sellerId, CancellationToken cancellationToken) =>
        orders.SoldProductIdsAsync(sellerId, cancellationToken);
}

/// <summary>Lo que de verdad se pago por una pieza (HU-58).</summary>
/// <param name="ProductId">La publicacion (las ofertas directas no tienen).</param>
/// <param name="Title">Nombre al momento del pedido.</param>
/// <param name="PriceCents">Precio por pieza.</param>
internal sealed record SoldPrice(string ProductId, string Title, long PriceCents);

/// <summary>Contrato publico de M-08 para M-11 (HU-58): los precios de los pedidos completados de un campus.</summary>
internal interface ISoldPrices
{
    /// <summary>Los mas recientes, solo los que salieron de una publicacion.</summary>
    /// <param name="communityId">Campus.</param>
    /// <param name="limit">Maximo de pedidos.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los precios.</returns>
    Task<IReadOnlyList<SoldPrice>> RecentAsync(string communityId, int limit, CancellationToken cancellationToken);
}

/// <summary>Implementacion sobre el repositorio de pedidos.</summary>
internal sealed class SoldPrices(IOrderRepository orders) : ISoldPrices
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<SoldPrice>> RecentAsync(string communityId, int limit, CancellationToken cancellationToken) =>
        [.. (await orders.FindCompletedByCommunityAsync(communityId, limit, cancellationToken).ConfigureAwait(false))
            .Where(o => o.Item.ProductId is not null && o.Item.PriceCents > 0)
            .Select(o => new SoldPrice(o.Item.ProductId!, o.Item.Title, o.Item.PriceCents))];
}

/// <summary>Un punto de entrega del campus para otro modulo.</summary>
/// <param name="Slug">Id del punto.</param>
/// <param name="Name">Nombre.</param>
internal sealed record MeetingPointSummary(string Slug, string Name);

/// <summary>Contrato publico de M-08: los puntos de entrega activos de un campus (HU-33: la IA elige uno de ellos).</summary>
internal interface IMeetingPointDirectory
{
    /// <summary>Los puntos activos, en su orden.</summary>
    /// <param name="communityId">Campus.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los puntos.</returns>
    Task<IReadOnlyList<MeetingPointSummary>> ListAsync(string communityId, CancellationToken cancellationToken);
}

/// <summary>Implementacion sobre el repositorio de puntos.</summary>
internal sealed class MeetingPointDirectory(IMeetingPointRepository points) : IMeetingPointDirectory
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<MeetingPointSummary>> ListAsync(string communityId, CancellationToken cancellationToken) =>
        (await points.ListActiveAsync(communityId, cancellationToken).ConfigureAwait(false))
            .Select(p => new MeetingPointSummary(p.Slug, p.Name))
            .ToList();
}

/// <summary>
/// Borrado de una cuenta (HU-46, R11): sus pedidos abiertos se cancelan y su nombre se reemplaza en los que conserva
/// la otra parte (su historial de compras o ventas no desaparece). Las piezas de sus pedidos confirmados regresan a
/// la publicacion (HU-24).
/// </summary>
internal sealed class OrderAccountEraser(IOrderRepository orders, IProductStock stock, TimeProvider time) : IAccountDataEraser
{
    /// <inheritdoc />
    public async Task EraseAsync(string userId, CancellationToken cancellationToken)
    {
        var confirmed = await orders.FindConfirmedByUserAsync(userId, cancellationToken).ConfigureAwait(false);
        await orders.ReleaseAccountAsync(userId, OrderService.DeletedName, time.GetUtcNow().UtcDateTime, cancellationToken).ConfigureAwait(false);
        foreach (var item in confirmed.Select(o => o.Item).Where(i => i.ProductId is not null))
        {
            await stock.ReleaseAsync(item.ProductId!, item.Quantity, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// SCRUM-130 (HU-46): lo que una cuenta tiene en curso en M-08. Un pedido pendiente o confirmado (como comprador o
/// vendedor) y un apartado activo detienen la eliminacion, con el motivo.
/// </summary>
/// <param name="orders">Pedidos.</param>
/// <param name="reservations">Apartados.</param>
internal sealed class OrderDeletionGuard(IOrderRepository orders, IReservationRepository reservations) : IAccountDeletionGuard
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> PendingAsync(string userId, CancellationToken cancellationToken)
    {
        var (purchases, sales) = await orders.CountOpenByUserAsync(userId, cancellationToken).ConfigureAwait(false);
        var reserved = (await reservations.FindActiveByUserAsync(userId, cancellationToken).ConfigureAwait(false)).Count;

        var pending = new List<string>();
        if (purchases > 0)
        {
            pending.Add(purchases == 1 ? "1 compra en curso" : $"{purchases} compras en curso");
        }

        if (sales > 0)
        {
            pending.Add(sales == 1 ? "1 venta en curso" : $"{sales} ventas en curso");
        }

        if (reserved > 0)
        {
            pending.Add(reserved == 1 ? "1 apartado activo" : $"{reserved} apartados activos");
        }

        return pending;
    }
}
