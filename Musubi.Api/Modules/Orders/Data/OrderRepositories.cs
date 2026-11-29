using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;
using Musubi.Api.Modules.Auth.Data;
using Musubi.Api.Platform.Data;

namespace Musubi.Api.Modules.Orders.Data;

// Persistencia de los pedidos (HU-23). Mongo e InMemory pasan la misma bateria (TestShared/Orders).

/// <summary>HU-42 (operaciones): los pedidos completados en un periodo.</summary>
/// <param name="Completed">Pedidos completados.</param>
/// <param name="Units">Piezas vendidas en ellos.</param>
/// <param name="FromOffers">Los que nacieron de una oferta a una solicitud "Se busca".</param>
internal sealed record OrderUsage(long Completed, long Units, long FromOffers);

/// <summary>Pedidos.</summary>
internal interface IOrderRepository
{
    /// <summary>El siguiente consecutivo del campus (MS-1001, MS-1002...), atomico.</summary>
    /// <param name="communityId">Campus.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El numero.</returns>
    Task<int> NextNumberAsync(string communityId, CancellationToken cancellationToken);

    /// <summary>Guarda un pedido si su conversacion no tiene otro abierto (<c>ux_conversation_open</c>).</summary>
    /// <param name="order">El pedido.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns><c>false</c> si ya habia uno abierto (dos toques a la vez).</returns>
    Task<bool> TryInsertAsync(OrderDocument order, CancellationToken cancellationToken);

    /// <summary>Un pedido por id, o <c>null</c>.</summary>
    /// <param name="id">Id.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido o <c>null</c>.</returns>
    Task<OrderDocument?> FindByIdAsync(string id, CancellationToken cancellationToken);

    /// <summary>Los pedidos de una conversacion, del mas nuevo al mas viejo.</summary>
    /// <param name="conversationId">Conversacion.</param>
    /// <param name="limit">Maximo.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los pedidos.</returns>
    Task<IReadOnlyList<OrderDocument>> FindByConversationAsync(string conversationId, int limit, CancellationToken cancellationToken);

    /// <summary>Registra como se paga un pedido pendiente de quien compra (RN-18). Elegir de nuevo lo reemplaza.</summary>
    /// <param name="id">El pedido.</param>
    /// <param name="buyerId">Quien compra (va en el filtro, OWASP API1).</param>
    /// <param name="method">Ver <see cref="PaymentMethods"/>.</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido cambiado, o <c>null</c> si no es suyo o ya no esta pendiente.</returns>
    Task<OrderDocument?> SetPaymentAsync(string id, string buyerId, string method, DateTime now, CancellationToken cancellationToken);

    /// <summary>
    /// Quien vende acepta un pedido pendiente que se paga en efectivo (HU-24, RF-34) y se guarda su codigo de entrega
    /// (HU-55). El vendedor, el estado y el pago van en el filtro (OWASP API1; dos toques a la vez no lo aceptan dos
    /// veces). La transferencia se acepta con <see cref="ConfirmTransferAsync"/>.
    /// </summary>
    /// <param name="id">El pedido.</param>
    /// <param name="sellerId">Quien vende (del token).</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="deliveryCode">El codigo de entrega (4 digitos) que vera quien compra.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido confirmado, o <c>null</c> si no cambio.</returns>
    Task<OrderDocument?> AcceptAsync(string id, string sellerId, DateTime now, string deliveryCode, CancellationToken cancellationToken);

    /// <summary>
    /// HU-55 "Ya transferi": quien compra captura la referencia de un pedido pendiente que paga por transferencia.
    /// Repetirlo la reemplaza y borra el "Todavia no me llega" anterior.
    /// </summary>
    /// <param name="id">El pedido.</param>
    /// <param name="buyerId">Quien compra (va en el filtro, OWASP API1).</param>
    /// <param name="reference">La referencia o clave de rastreo, ya limpia.</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido, o <c>null</c> si no es suyo, ya no esta pendiente o no se paga por transferencia.</returns>
    Task<OrderDocument?> ReportTransferAsync(string id, string buyerId, string reference, DateTime now, CancellationToken cancellationToken);

    /// <summary>HU-55 "Todavia no me llega": quien vende aun no ve la transferencia que le avisaron.</summary>
    /// <param name="id">El pedido.</param>
    /// <param name="sellerId">Quien vende (va en el filtro).</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido, o <c>null</c> si no es suyo, ya no esta pendiente o aun no le avisan.</returns>
    Task<OrderDocument?> MarkTransferNotReceivedAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken);

    /// <summary>
    /// HU-55 "Si, me llego el pago": quien vende valida la transferencia y el pedido pasa a Confirmado (acepta el
    /// pedido, HU-24). Solo con la referencia ya capturada.
    /// </summary>
    /// <param name="id">El pedido.</param>
    /// <param name="sellerId">Quien vende (va en el filtro).</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido confirmado, o <c>null</c> si no cambio.</returns>
    Task<OrderDocument?> ConfirmTransferAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken);

    /// <summary>
    /// HU-55: gasta un intento de quien vende al escribir el codigo de entrega (pedido confirmado en efectivo). Atomico:
    /// con los intentos agotados no cambia nada, aunque lleguen varios a la vez.
    /// </summary>
    /// <param name="id">El pedido.</param>
    /// <param name="sellerId">Quien vende (va en el filtro).</param>
    /// <param name="maxAttempts">Intentos permitidos.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido con el intento contado, o <c>null</c> si no es suyo, no aplica o ya no le quedan.</returns>
    Task<OrderDocument?> UseCodeAttemptAsync(string id, string sellerId, int maxAttempts, CancellationToken cancellationToken);

    /// <summary>
    /// HU-55: el codigo correcto completa el pedido en efectivo: cuenta como la entrega de los dos (RN-19) y conserva la
    /// hora de quien ya la hubiera confirmado.
    /// </summary>
    /// <param name="id">El pedido.</param>
    /// <param name="sellerId">Quien vende (va en el filtro).</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido completado, o <c>null</c> si no cambio.</returns>
    Task<OrderDocument?> CompleteWithCodeAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken);

    /// <summary>
    /// HU-55: los pedidos pendientes por transferencia cuyo aviso "Ya transferi" es anterior a un momento (el
    /// recordatorio de las 24 h a quien vende), del mas viejo al mas nuevo.
    /// </summary>
    /// <param name="reportedBefore">Avisados antes de (UTC).</param>
    /// <param name="limit">Maximo.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los pedidos.</returns>
    Task<IReadOnlyList<OrderDocument>> FindTransfersToRemindAsync(DateTime reportedBefore, int limit, CancellationToken cancellationToken);

    /// <summary>HU-62: los pedidos confirmados cuya entrega cae en <c>(after, until]</c>, los mas proximos primero.</summary>
    /// <param name="after">Desde (UTC, sin incluir).</param>
    /// <param name="until">Hasta (UTC, incluido).</param>
    /// <param name="limit">Cuantos como maximo.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los pedidos.</returns>
    Task<IReadOnlyList<OrderDocument>> FindDeliveriesBetweenAsync(DateTime after, DateTime until, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// HU-62: una de las partes avisa "Ya llegue" en un pedido confirmado. Solo la primera vez cambia algo, para que dos
    /// toques a la vez no avisen dos veces.
    /// </summary>
    /// <param name="id">El pedido.</param>
    /// <param name="userId">Quien avisa (del token).</param>
    /// <param name="role">Su papel (<see cref="OrderRoles"/>).</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido, o <c>null</c> si no es suyo, no esta confirmado o ya lo habia avisado.</returns>
    Task<OrderDocument?> MarkArrivedAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken);

    /// <summary>Una de las partes cancela (o rechaza) un pedido pendiente o confirmado, con su motivo (HU-24, RN-20).</summary>
    /// <param name="id">El pedido.</param>
    /// <param name="userId">Quien cancela (del token).</param>
    /// <param name="role">Su papel en el pedido (<see cref="OrderRoles"/>): va en el filtro.</param>
    /// <param name="reason">Ver <see cref="CancelReasons"/>.</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido cancelado (su <c>history</c> dice de que estado venia), o <c>null</c> si no cambio.</returns>
    Task<OrderDocument?> CancelAsync(string id, string userId, string role, string reason, DateTime now, CancellationToken cancellationToken);

    /// <summary>
    /// Una de las partes confirma su lado de la entrega en un pedido confirmado (HU-24, RN-19). Repetirlo conserva la
    /// primera hora.
    /// </summary>
    /// <param name="id">El pedido.</param>
    /// <param name="userId">Quien confirma (del token).</param>
    /// <param name="role">Su papel (<see cref="OrderRoles"/>).</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido, o <c>null</c> si no es suyo o no esta confirmado.</returns>
    Task<OrderDocument?> ConfirmHandoverAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken);

    /// <summary>Completa un pedido confirmado cuando ya confirmaron la entrega los dos (HU-24, RN-19).</summary>
    /// <param name="id">El pedido.</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El pedido completado, o <c>null</c> si falta alguno o ya se completo.</returns>
    Task<OrderDocument?> CompleteAsync(string id, DateTime now, CancellationToken cancellationToken);

    /// <summary>Los pedidos confirmados de una persona (las piezas que se liberan al borrar su cuenta, HU-24).</summary>
    /// <param name="userId">La persona.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los pedidos.</returns>
    Task<IReadOnlyList<OrderDocument>> FindConfirmedByUserAsync(string userId, CancellationToken cancellationToken);

    /// <summary>HU-58: los pedidos completados de un campus, del mas nuevo al mas viejo (lo que de verdad se pago).</summary>
    /// <param name="communityId">Campus.</param>
    /// <param name="limit">Maximo.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los pedidos.</returns>
    Task<IReadOnlyList<OrderDocument>> FindCompletedByCommunityAsync(string communityId, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Marca que una parte califico un pedido completado (HU-27, HU-45). Atomico: si ya califico, o el pedido no esta
    /// completado o no es suyo, no cambia nada (RN-24).
    /// </summary>
    /// <param name="id">El pedido.</param>
    /// <param name="userId">Quien califica.</param>
    /// <param name="role">Su parte (<see cref="OrderRoles"/>).</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns><c>true</c> si se marco.</returns>
    Task<bool> MarkRatedAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken);

    /// <summary>"Mis pedidos" (HU-25): los de quien compra, del mas nuevo al mas viejo (indice <c>ix_buyer_id</c>).</summary>
    /// <param name="buyerId">Quien compra (del token).</param>
    /// <param name="statuses">Los estados de la pestana, o <c>null</c> para todos.</param>
    /// <param name="beforeId">Cursor: solo los anteriores a este id, o <c>null</c> desde el principio.</param>
    /// <param name="limit">Cuantos.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los pedidos.</returns>
    Task<IReadOnlyList<OrderDocument>> FindByBuyerAsync(
        string buyerId,
        IReadOnlyList<string>? statuses,
        string? beforeId,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>"Vendidos" (HU-26): las ventas completadas de quien vende, de la mas nueva a la mas vieja (<c>ix_seller_id</c>).</summary>
    /// <param name="sellerId">Quien vende (del token).</param>
    /// <param name="beforeId">Cursor: solo las anteriores a este id, o <c>null</c>.</param>
    /// <param name="limit">Cuantas.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los pedidos completados.</returns>
    Task<IReadOnlyList<OrderDocument>> FindSalesAsync(string sellerId, string? beforeId, int limit, CancellationToken cancellationToken);

    /// <summary>Cuantas ventas completadas tiene quien vende y su total en centavos (la tarjeta de "Vendidos").</summary>
    /// <param name="sellerId">Quien vende.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El numero y el total.</returns>
    Task<(long Count, long TotalCents)> SalesSummaryAsync(string sellerId, CancellationToken cancellationToken);

    /// <summary>Las publicaciones de quien vende con al menos un pedido completado (HU-26).</summary>
    /// <param name="sellerId">Quien vende.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los ids, sin repetir.</returns>
    Task<IReadOnlyCollection<string>> SoldProductIdsAsync(string sellerId, CancellationToken cancellationToken);

    /// <summary>Cuantos pedidos tiene quien compra en cada estado (los numeros de las pestanas de HU-25).</summary>
    /// <param name="buyerId">Quien compra.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Estado → cuantos.</returns>
    Task<IReadOnlyDictionary<string, long>> CountByBuyerAsync(string buyerId, CancellationToken cancellationToken);

    /// <summary>Si una publicacion tiene pedidos pendientes o confirmados (RN-07; indice <c>ix_product_status</c>).</summary>
    /// <param name="productId">La publicacion.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns><c>true</c> si tiene.</returns>
    Task<bool> HasOpenForProductAsync(string productId, CancellationToken cancellationToken);

    /// <summary>
    /// SCRUM-130: cuantos pedidos abiertos (pendientes o confirmados) tiene una persona como compradora y como
    /// vendedora. Si hay alguno, no puede eliminar su cuenta.
    /// </summary>
    /// <param name="userId">La persona.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los dos conteos.</returns>
    Task<(long AsBuyer, long AsSeller)> CountOpenByUserAsync(string userId, CancellationToken cancellationToken);

    /// <summary>
    /// Borrado de una cuenta (HU-46, R11): cancela sus pedidos abiertos y reemplaza su nombre en los que conserva la
    /// otra parte.
    /// </summary>
    /// <param name="userId">La persona.</param>
    /// <param name="replacementName">El nombre que queda.</param>
    /// <param name="now">Ahora (UTC).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Cuantos pedidos abiertos se cancelaron.</returns>
    Task<long> ReleaseAccountAsync(string userId, string replacementName, DateTime now, CancellationToken cancellationToken);

    /// <summary>HU-42 (operaciones): los pedidos que se completaron en el periodo.</summary>
    /// <param name="communityId">Campus.</param>
    /// <param name="from">Inicio del periodo (UTC, inclusivo).</param>
    /// <param name="to">Fin del periodo (UTC, exclusivo).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los conteos.</returns>
    Task<OrderUsage> UsageAsync(string communityId, DateTime from, DateTime to, CancellationToken cancellationToken);

    /// <summary>HU-42 (chat): cuantas de estas conversaciones tienen al menos un pedido.</summary>
    /// <param name="conversationIds">Las conversaciones.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Cuantas.</returns>
    Task<long> CountConversationsWithOrdersAsync(IReadOnlyCollection<string> conversationIds, CancellationToken cancellationToken);

    /// <summary>HU-42 (vendedores): cuando se completo un pedido de cada una de estas publicaciones.</summary>
    /// <param name="productIds">Las publicaciones.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Publicacion y fecha de cada pedido completado.</returns>
    Task<IReadOnlyList<(string ProductId, DateTime CompletedAt)>> CompletedForProductsAsync(IReadOnlyCollection<string> productIds, CancellationToken cancellationToken);
}

/// <summary>Puntos de entrega del campus.</summary>
internal interface IMeetingPointRepository
{
    /// <summary>Los puntos activos del campus, en su orden.</summary>
    /// <param name="communityId">Campus.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Los puntos.</returns>
    Task<IReadOnlyList<MeetingPointDocument>> ListActiveAsync(string communityId, CancellationToken cancellationToken);
}

/// <summary>Pedidos en MongoDB (indices de db/014-pedidos.js).</summary>
internal sealed class MongoOrderRepository(IMongoDatabase database) : IOrderRepository
{
    private static readonly FilterDefinitionBuilder<OrderDocument> Filter = Builders<OrderDocument>.Filter;

    private readonly IMongoCollection<OrderDocument> orders = database.GetCollection<OrderDocument>(MongoSchema.Orders);
    private readonly IMongoCollection<BsonDocument> counters = database.GetCollection<BsonDocument>(MongoSchema.Counters);

    /// <inheritdoc />
    public async Task<int> NextNumberAsync(string communityId, CancellationToken cancellationToken)
    {
        var counter = await counters.FindOneAndUpdateAsync(
            new BsonDocument("_id", OrderNumbers.CounterId(communityId)),
            new BsonDocument("$inc", new BsonDocument("seq", 1)),
            new FindOneAndUpdateOptions<BsonDocument> { IsUpsert = true, ReturnDocument = ReturnDocument.After },
            cancellationToken).ConfigureAwait(false);
        return OrderNumbers.First - 1 + counter["seq"].ToInt32();
    }

    /// <inheritdoc />
    public async Task<bool> TryInsertAsync(OrderDocument order, CancellationToken cancellationToken)
    {
        try
        {
            await orders.InsertOneAsync(order, cancellationToken: cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            // ux_conversation_open: gana el primero de dos toques a la vez.
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<OrderDocument?> FindByIdAsync(string id, CancellationToken cancellationToken) =>
        ObjectId.TryParse(id, out _)
            ? await orders.Find(o => o.Id == id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<IReadOnlyList<OrderDocument>> FindByConversationAsync(string conversationId, int limit, CancellationToken cancellationToken) =>
        ObjectId.TryParse(conversationId, out _)
            ? await orders.Find(o => o.ConversationId == conversationId)
                .SortByDescending(o => o.Id)
                .Limit(limit)
                .ToListAsync(cancellationToken).ConfigureAwait(false)
            : [];

    /// <inheritdoc />
    public async Task<OrderDocument?> SetPaymentAsync(string id, string buyerId, string method, DateTime now, CancellationToken cancellationToken) =>
        ObjectId.TryParse(id, out _) && ObjectId.TryParse(buyerId, out _)
            ? await orders.FindOneAndUpdateAsync(
                Filter.Eq(o => o.Id, id) & Filter.Eq(o => o.BuyerId, buyerId) & Filter.Eq(o => o.Status, OrderStatuses.Pending)
                    & Filter.Exists("payment.reportedAt", exists: false),
                Builders<OrderDocument>.Update
                    .Set(o => o.Payment, new OrderPayment { Method = method, ChosenAt = now })
                    .Set(o => o.UpdatedAt, now),
                new FindOneAndUpdateOptions<OrderDocument> { ReturnDocument = ReturnDocument.After },
                cancellationToken).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<OrderDocument?> AcceptAsync(string id, string sellerId, DateTime now, string deliveryCode, CancellationToken cancellationToken) =>
        ObjectId.TryParse(id, out _) && ObjectId.TryParse(sellerId, out _)
            ? await orders.FindOneAndUpdateAsync(
                Filter.Eq(o => o.Id, id) & Filter.Eq(o => o.SellerId, sellerId) & Filter.Eq(o => o.Status, OrderStatuses.Pending)
                    & Filter.Eq("payment.method", PaymentMethods.Cash),
                Builders<OrderDocument>.Update
                    .Set(o => o.Status, OrderStatuses.Confirmed)
                    .Set("payment.deliveryCode", deliveryCode)
                    .Set(o => o.UpdatedAt, now)
                    .Push(o => o.History, new OrderTransition { Status = OrderStatuses.Confirmed, At = now }),
                After,
                cancellationToken).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<OrderDocument?> ReportTransferAsync(string id, string buyerId, string reference, DateTime now, CancellationToken cancellationToken) =>
        ObjectId.TryParse(id, out _) && ObjectId.TryParse(buyerId, out _)
            ? await orders.FindOneAndUpdateAsync(
                Filter.Eq(o => o.Id, id) & Filter.Eq(o => o.BuyerId, buyerId) & Filter.Eq(o => o.Status, OrderStatuses.Pending)
                    & Filter.Eq("payment.method", PaymentMethods.Transfer),
                Builders<OrderDocument>.Update
                    .Set("payment.reference", reference)
                    .Set("payment.reportedAt", now)
                    .Unset("payment.notReceivedAt")
                    .Set(o => o.UpdatedAt, now),
                After,
                cancellationToken).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<OrderDocument?> MarkTransferNotReceivedAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken) =>
        ObjectId.TryParse(id, out _) && ObjectId.TryParse(sellerId, out _)
            ? await orders.FindOneAndUpdateAsync(
                Filter.Eq(o => o.Id, id) & Filter.Eq(o => o.SellerId, sellerId) & Filter.Eq(o => o.Status, OrderStatuses.Pending)
                    & Filter.Eq("payment.method", PaymentMethods.Transfer) & Filter.Exists("payment.reportedAt"),
                Builders<OrderDocument>.Update.Set("payment.notReceivedAt", now).Set(o => o.UpdatedAt, now),
                After,
                cancellationToken).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<OrderDocument?> ConfirmTransferAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken) =>
        ObjectId.TryParse(id, out _) && ObjectId.TryParse(sellerId, out _)
            ? await orders.FindOneAndUpdateAsync(
                Filter.Eq(o => o.Id, id) & Filter.Eq(o => o.SellerId, sellerId) & Filter.Eq(o => o.Status, OrderStatuses.Pending)
                    & Filter.Eq("payment.method", PaymentMethods.Transfer) & Filter.Exists("payment.reportedAt"),
                Builders<OrderDocument>.Update
                    .Set(o => o.Status, OrderStatuses.Confirmed)
                    .Set("payment.validatedAt", now)
                    .Unset("payment.notReceivedAt")
                    .Set(o => o.UpdatedAt, now)
                    .Push(o => o.History, new OrderTransition { Status = OrderStatuses.Confirmed, At = now }),
                After,
                cancellationToken).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<OrderDocument?> UseCodeAttemptAsync(string id, string sellerId, int maxAttempts, CancellationToken cancellationToken) =>
        ObjectId.TryParse(id, out _) && ObjectId.TryParse(sellerId, out _)
            ? await orders.FindOneAndUpdateAsync(
                Filter.Eq(o => o.Id, id) & Filter.Eq(o => o.SellerId, sellerId) & Filter.Eq(o => o.Status, OrderStatuses.Confirmed)
                    & Filter.Eq("payment.method", PaymentMethods.Cash) & Filter.Exists("payment.deliveryCode")
                    & (Filter.Exists("payment.codeAttempts", exists: false) | Filter.Lt("payment.codeAttempts", maxAttempts)),
                Builders<OrderDocument>.Update.Inc("payment.codeAttempts", 1),
                After,
                cancellationToken).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<OrderDocument?> CompleteWithCodeAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken) =>
        ObjectId.TryParse(id, out _) && ObjectId.TryParse(sellerId, out _)
            ? await orders.FindOneAndUpdateAsync(
                Filter.Eq(o => o.Id, id) & Filter.Eq(o => o.SellerId, sellerId) & Filter.Eq(o => o.Status, OrderStatuses.Confirmed)
                    & Filter.Eq("payment.method", PaymentMethods.Cash),
                // $min deja la hora de quien ya hubiera confirmado (es anterior) y pone la de ahora a quien falte.
                Builders<OrderDocument>.Update
                    .Min("handover.buyerAt", now)
                    .Min("handover.sellerAt", now)
                    .Set(o => o.Status, OrderStatuses.Completed)
                    .Set(o => o.UpdatedAt, now)
                    .Push(o => o.History, new OrderTransition { Status = OrderStatuses.Completed, At = now }),
                After,
                cancellationToken).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<IReadOnlyList<OrderDocument>> FindTransfersToRemindAsync(DateTime reportedBefore, int limit, CancellationToken cancellationToken) =>
        await orders.Find(
                Filter.Eq(o => o.Status, OrderStatuses.Pending) & Filter.Eq("payment.method", PaymentMethods.Transfer)
                    & Filter.Lte("payment.reportedAt", reportedBefore))
            .Sort(Builders<OrderDocument>.Sort.Ascending("payment.reportedAt"))
            .Limit(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<OrderDocument>> FindDeliveriesBetweenAsync(DateTime after, DateTime until, int limit, CancellationToken cancellationToken) =>
        await orders.Find(
                Filter.Eq(o => o.Status, OrderStatuses.Confirmed) & Filter.Gt("delivery.at", after) & Filter.Lte("delivery.at", until))
            .Sort(Builders<OrderDocument>.Sort.Ascending("delivery.at"))
            .Limit(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<OrderDocument?> MarkArrivedAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken)
    {
        if (!ObjectId.TryParse(id, out _) || !ObjectId.TryParse(userId, out _))
        {
            return null;
        }

        var field = string.Equals(role, OrderRoles.Seller, StringComparison.Ordinal) ? "handover.sellerArrivedAt" : "handover.buyerArrivedAt";
        return await orders.FindOneAndUpdateAsync(
            Filter.Eq(o => o.Id, id) & Party(userId, role) & Filter.Eq(o => o.Status, OrderStatuses.Confirmed) & Filter.Exists(field, exists: false),
            Builders<OrderDocument>.Update.Set(field, now).Set(o => o.UpdatedAt, now),
            After,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<OrderDocument?> CancelAsync(string id, string userId, string role, string reason, DateTime now, CancellationToken cancellationToken) =>
        ObjectId.TryParse(id, out _) && ObjectId.TryParse(userId, out _)
            ? await orders.FindOneAndUpdateAsync(
                Filter.Eq(o => o.Id, id) & Party(userId, role) & Filter.In(o => o.Status, OrderStatuses.Open),
                Builders<OrderDocument>.Update
                    .Set(o => o.Status, OrderStatuses.Cancelled)
                    .Set(o => o.Cancellation, new OrderCancellation { By = role, Reason = reason, At = now })
                    .Set(o => o.UpdatedAt, now)
                    .Push(o => o.History, new OrderTransition { Status = OrderStatuses.Cancelled, At = now, Reason = reason }),
                After,
                cancellationToken).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<OrderDocument?> ConfirmHandoverAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken)
    {
        if (!ObjectId.TryParse(id, out _) || !ObjectId.TryParse(userId, out _))
        {
            return null;
        }

        // $ifNull conserva la primera hora: confirmar dos veces no cambia nada.
        var field = string.Equals(role, OrderRoles.Seller, StringComparison.Ordinal) ? "handover.sellerAt" : "handover.buyerAt";
        var stage = new BsonDocument("$set", new BsonDocument
        {
            { field, new BsonDocument("$ifNull", new BsonArray { "$" + field, new BsonDateTime(now) }) },
            { "updatedAt", new BsonDateTime(now) },
        });
        return await orders.FindOneAndUpdateAsync(
            Filter.Eq(o => o.Id, id) & Party(userId, role) & Filter.Eq(o => o.Status, OrderStatuses.Confirmed),
            new PipelineUpdateDefinition<OrderDocument>(new BsonDocumentStagePipelineDefinition<OrderDocument, OrderDocument>([stage])),
            After,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<OrderDocument?> CompleteAsync(string id, DateTime now, CancellationToken cancellationToken) =>
        ObjectId.TryParse(id, out _)
            ? await orders.FindOneAndUpdateAsync(
                Filter.Eq(o => o.Id, id) & Filter.Eq(o => o.Status, OrderStatuses.Confirmed)
                    & Filter.Exists("handover.buyerAt") & Filter.Exists("handover.sellerAt"),
                Builders<OrderDocument>.Update
                    .Set(o => o.Status, OrderStatuses.Completed)
                    .Set(o => o.UpdatedAt, now)
                    .Push(o => o.History, new OrderTransition { Status = OrderStatuses.Completed, At = now }),
                After,
                cancellationToken).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<IReadOnlyList<OrderDocument>> FindCompletedByCommunityAsync(string communityId, int limit, CancellationToken cancellationToken) =>
        ObjectId.TryParse(communityId, out _)
            // ix_community_status_id (db/033) resuelve el filtro y el orden.
            ? await orders.Find(Filter.Eq(o => o.CommunityId, communityId) & Filter.Eq(o => o.Status, OrderStatuses.Completed))
                .SortByDescending(o => o.Id)
                .Limit(limit)
                .ToListAsync(cancellationToken).ConfigureAwait(false)
            : [];

    /// <inheritdoc />
    public async Task<IReadOnlyList<OrderDocument>> FindConfirmedByUserAsync(string userId, CancellationToken cancellationToken) =>
        ObjectId.TryParse(userId, out _)
            ? await orders.Find((Filter.Eq(o => o.BuyerId, userId) | Filter.Eq(o => o.SellerId, userId)) & Filter.Eq(o => o.Status, OrderStatuses.Confirmed))
                .ToListAsync(cancellationToken).ConfigureAwait(false)
            : [];

    /// <inheritdoc />
    public async Task<bool> MarkRatedAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken)
    {
        if (!ObjectId.TryParse(id, out _) || !ObjectId.TryParse(userId, out _))
        {
            return false;
        }

        var field = string.Equals(role, OrderRoles.Seller, StringComparison.Ordinal) ? "ratings.sellerAt" : "ratings.buyerAt";
        var result = await orders.UpdateOneAsync(
            Filter.Eq(o => o.Id, id) & Party(userId, role) & Filter.Eq(o => o.Status, OrderStatuses.Completed) & Filter.Exists(field, exists: false),
            Builders<OrderDocument>.Update.Set(field, now),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.ModifiedCount == 1;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OrderDocument>> FindByBuyerAsync(
        string buyerId,
        IReadOnlyList<string>? statuses,
        string? beforeId,
        int limit,
        CancellationToken cancellationToken)
    {
        var filter = Filter.Eq(o => o.BuyerId, buyerId);
        if (statuses is not null)
        {
            filter &= Filter.In(o => o.Status, statuses);
        }

        if (beforeId is not null)
        {
            filter &= Filter.Lt("_id", ObjectId.Parse(beforeId));
        }

        return await orders.Find(filter)
            .SortByDescending(o => o.Id)
            .Limit(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OrderDocument>> FindSalesAsync(string sellerId, string? beforeId, int limit, CancellationToken cancellationToken)
    {
        var filter = Filter.Eq(o => o.SellerId, sellerId) & Filter.Eq(o => o.Status, OrderStatuses.Completed);
        if (beforeId is not null)
        {
            filter &= Filter.Lt("_id", ObjectId.Parse(beforeId));
        }

        return await orders.Find(filter)
            .SortByDescending(o => o.Id)
            .Limit(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<(long Count, long TotalCents)> SalesSummaryAsync(string sellerId, CancellationToken cancellationToken)
    {
        // Un solo viaje: $match con ix_seller_id y $group con el numero y la suma.
        var groups = await orders.Aggregate()
            .Match(Filter.Eq(o => o.SellerId, sellerId) & Filter.Eq(o => o.Status, OrderStatuses.Completed))
            .Group(o => o.SellerId, g => new { Count = g.LongCount(), Total = g.Sum(o => o.Item.TotalCents) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return groups.Count == 0 ? (0, 0) : (groups[0].Count, groups[0].Total);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyCollection<string>> SoldProductIdsAsync(string sellerId, CancellationToken cancellationToken)
    {
        var ids = await orders.Find(
                Filter.Eq(o => o.SellerId, sellerId) & Filter.Eq(o => o.Status, OrderStatuses.Completed) & Filter.Ne(o => o.Item.ProductId, null))
            .Project(o => o.Item.ProductId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return ids.OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, long>> CountByBuyerAsync(string buyerId, CancellationToken cancellationToken)
    {
        // Un solo viaje: $match con ix_buyer_id y $group por estado (como "Mis productos", HU-08).
        var groups = await orders.Aggregate()
            .Match(Filter.Eq(o => o.BuyerId, buyerId))
            .Group(o => o.Status, g => new { Status = g.Key, Count = g.LongCount() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return groups.ToDictionary(g => g.Status, g => g.Count, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public async Task<bool> HasOpenForProductAsync(string productId, CancellationToken cancellationToken) =>
        ObjectId.TryParse(productId, out _)
            && await orders.Find(Filter.Eq(o => o.Item.ProductId, productId) & Filter.In(o => o.Status, OrderStatuses.Open))
                .Limit(1)
                .AnyAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<(long AsBuyer, long AsSeller)> CountOpenByUserAsync(string userId, CancellationToken cancellationToken)
    {
        if (!ObjectId.TryParse(userId, out _))
        {
            return (0, 0);
        }

        var open = Filter.In(o => o.Status, OrderStatuses.Open);
        var asBuyer = await orders.CountDocumentsAsync(Filter.Eq(o => o.BuyerId, userId) & open, cancellationToken: cancellationToken).ConfigureAwait(false);
        var asSeller = await orders.CountDocumentsAsync(Filter.Eq(o => o.SellerId, userId) & open, cancellationToken: cancellationToken).ConfigureAwait(false);
        return (asBuyer, asSeller);
    }

    /// <inheritdoc />
    public async Task<long> ReleaseAccountAsync(string userId, string replacementName, DateTime now, CancellationToken cancellationToken)
    {
        if (!ObjectId.TryParse(userId, out _))
        {
            return 0;
        }

        var cancelled = await orders.UpdateManyAsync(
            (Filter.Eq(o => o.BuyerId, userId) | Filter.Eq(o => o.SellerId, userId)) & Filter.In(o => o.Status, OrderStatuses.Open),
            Builders<OrderDocument>.Update
                .Set(o => o.Status, OrderStatuses.Cancelled)
                .Set(o => o.Cancellation, new OrderCancellation { By = OrderRoles.System, Reason = CancelReasons.AccountDeleted, At = now })
                .Set(o => o.UpdatedAt, now)
                .Push(o => o.History, new OrderTransition { Status = OrderStatuses.Cancelled, At = now, Reason = CancelReasons.AccountDeleted }),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await orders.UpdateManyAsync(
            o => o.BuyerId == userId,
            Builders<OrderDocument>.Update.Set(o => o.BuyerName, replacementName),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await orders.UpdateManyAsync(
            o => o.SellerId == userId,
            Builders<OrderDocument>.Update.Set(o => o.SellerName, replacementName),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return cancelled.ModifiedCount;
    }

    private static FindOneAndUpdateOptions<OrderDocument> After => new() { ReturnDocument = ReturnDocument.After };

    // La parte va en el filtro (OWASP API1): con el id de otra persona no cambia nada.
    private static FilterDefinition<OrderDocument> Party(string userId, string role) =>
        string.Equals(role, OrderRoles.Seller, StringComparison.Ordinal)
            ? Filter.Eq(o => o.SellerId, userId)
            : Filter.Eq(o => o.BuyerId, userId);

    /// <inheritdoc />
    public async Task<OrderUsage> UsageAsync(string communityId, DateTime from, DateTime to, CancellationToken cancellationToken)
    {
        if (!ObjectId.TryParse(communityId, out _))
        {
            return new OrderUsage(0, 0, 0);
        }

        var filter = Builders<OrderDocument>.Filter.Eq(o => o.CommunityId, communityId)
            & Builders<OrderDocument>.Filter.Eq(o => o.Status, OrderStatuses.Completed)
            & Builders<OrderDocument>.Filter.ElemMatch(o => o.History, h => h.Status == OrderStatuses.Completed && h.At >= from && h.At < to);
        var done = await orders.Find(filter).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new OrderUsage(done.Count, done.Sum(o => (long)o.Item.Quantity), done.Count(o => o.Item.Source == OrderSources.Offer));
    }

    /// <inheritdoc />
    public async Task<long> CountConversationsWithOrdersAsync(IReadOnlyCollection<string> conversationIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conversationIds);
        var ids = conversationIds.Where(id => ObjectId.TryParse(id, out _)).ToList();
        if (ids.Count == 0)
        {
            return 0;
        }

        using var cursor = await orders.DistinctAsync(o => o.ConversationId, Builders<OrderDocument>.Filter.In(o => o.ConversationId, ids), cancellationToken: cancellationToken).ConfigureAwait(false);
        return (await cursor.ToListAsync(cancellationToken).ConfigureAwait(false)).Count;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string ProductId, DateTime CompletedAt)>> CompletedForProductsAsync(IReadOnlyCollection<string> productIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        var ids = productIds.Where(id => ObjectId.TryParse(id, out _)).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var done = await orders.Find(Builders<OrderDocument>.Filter.Eq(o => o.Status, OrderStatuses.Completed) & Builders<OrderDocument>.Filter.In(o => o.Item.ProductId, ids))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. done.Select(o => (o.Item.ProductId!, OrderUsageRules.CompletedAt(o)))];
    }
}

/// <summary>Puntos de entrega en MongoDB (<c>ux_community_slug</c>).</summary>
internal sealed class MongoMeetingPointRepository(IMongoDatabase database) : IMeetingPointRepository
{
    private readonly IMongoCollection<MeetingPointDocument> points = database.GetCollection<MeetingPointDocument>(MongoSchema.MeetingPoints);

    /// <inheritdoc />
    public async Task<IReadOnlyList<MeetingPointDocument>> ListActiveAsync(string communityId, CancellationToken cancellationToken) =>
        ObjectId.TryParse(communityId, out _)
            ? await points.Find(p => p.CommunityId == communityId && p.Active)
                .SortBy(p => p.Order)
                .ToListAsync(cancellationToken).ConfigureAwait(false)
            : [];
}

/// <summary>Pedidos en memoria. Los documentos son inmutables: cada cambio reemplaza la entrada bajo el candado.</summary>
internal sealed class InMemoryOrderRepository : IOrderRepository
{
    private readonly Lock gate = new();
    private readonly List<OrderDocument> orders = [];
    private readonly Dictionary<string, int> counters = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<int> NextNumberAsync(string communityId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var seq = counters.GetValueOrDefault(OrderNumbers.CounterId(communityId)) + 1;
            counters[OrderNumbers.CounterId(communityId)] = seq;
            return Task.FromResult(OrderNumbers.First - 1 + seq);
        }
    }

    /// <inheritdoc />
    public Task<bool> TryInsertAsync(OrderDocument order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        lock (gate)
        {
            if (orders.Exists(o => string.Equals(o.ConversationId, order.ConversationId, StringComparison.Ordinal) && IsOpen(o)))
            {
                return Task.FromResult(false);
            }

            orders.Add(order);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<OrderDocument?> FindByIdAsync(string id, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            return Task.FromResult(orders.Find(o => string.Equals(o.Id, id, StringComparison.Ordinal)));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindByConversationAsync(string conversationId, int limit, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            IReadOnlyList<OrderDocument> found = orders
                .Where(o => string.Equals(o.ConversationId, conversationId, StringComparison.Ordinal))
                .OrderByDescending(o => o.Id, StringComparer.Ordinal)
                .Take(limit)
                .ToList();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<OrderDocument?> SetPaymentAsync(string id, string buyerId, string method, DateTime now, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var i = orders.FindIndex(o => string.Equals(o.Id, id, StringComparison.Ordinal)
                && string.Equals(o.BuyerId, buyerId, StringComparison.Ordinal)
                && o.Status == OrderStatuses.Pending
                && o.Payment?.ReportedAt is null);
            if (i < 0)
            {
                return Task.FromResult<OrderDocument?>(null);
            }

            orders[i] = Copy(orders[i], payment: new OrderPayment { Method = method, ChosenAt = now }, updatedAt: now);
            return Task.FromResult<OrderDocument?>(orders[i]);
        }
    }

    /// <inheritdoc />
    public Task<OrderDocument?> AcceptAsync(string id, string sellerId, DateTime now, string deliveryCode, CancellationToken cancellationToken) =>
        Task.FromResult(Change(
            o => IsSellers(o, id, sellerId, OrderStatuses.Pending) && o.Payment?.Method == PaymentMethods.Cash,
            o => Copy(
                o,
                payment: Pay(o.Payment!, deliveryCode: deliveryCode),
                status: OrderStatuses.Confirmed,
                transition: new OrderTransition { Status = OrderStatuses.Confirmed, At = now },
                updatedAt: now)));

    /// <inheritdoc />
    public Task<OrderDocument?> ReportTransferAsync(string id, string buyerId, string reference, DateTime now, CancellationToken cancellationToken) =>
        Task.FromResult(Change(
            o => Is(o, id) && string.Equals(o.BuyerId, buyerId, StringComparison.Ordinal) && o.Status == OrderStatuses.Pending
                && o.Payment?.Method == PaymentMethods.Transfer,
            o => Copy(o, payment: Pay(o.Payment!, reference: reference, reportedAt: now, clearNotReceived: true), updatedAt: now)));

    /// <inheritdoc />
    public Task<OrderDocument?> MarkTransferNotReceivedAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken) =>
        Task.FromResult(Change(
            o => IsSellers(o, id, sellerId, OrderStatuses.Pending) && o.Payment is { Method: PaymentMethods.Transfer, ReportedAt: not null },
            o => Copy(o, payment: Pay(o.Payment!, notReceivedAt: now), updatedAt: now)));

    /// <inheritdoc />
    public Task<OrderDocument?> ConfirmTransferAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken) =>
        Task.FromResult(Change(
            o => IsSellers(o, id, sellerId, OrderStatuses.Pending) && o.Payment is { Method: PaymentMethods.Transfer, ReportedAt: not null },
            o => Copy(
                o,
                payment: Pay(o.Payment!, validatedAt: now, clearNotReceived: true),
                status: OrderStatuses.Confirmed,
                transition: new OrderTransition { Status = OrderStatuses.Confirmed, At = now },
                updatedAt: now)));

    /// <inheritdoc />
    public Task<OrderDocument?> UseCodeAttemptAsync(string id, string sellerId, int maxAttempts, CancellationToken cancellationToken) =>
        Task.FromResult(Change(
            o => IsSellers(o, id, sellerId, OrderStatuses.Confirmed)
                && o.Payment is { Method: PaymentMethods.Cash, DeliveryCode: not null } payment && payment.CodeAttempts < maxAttempts,
            o => Copy(o, payment: Pay(o.Payment!, codeAttempts: o.Payment!.CodeAttempts + 1))));

    /// <inheritdoc />
    public Task<OrderDocument?> CompleteWithCodeAsync(string id, string sellerId, DateTime now, CancellationToken cancellationToken) =>
        Task.FromResult(Change(
            o => IsSellers(o, id, sellerId, OrderStatuses.Confirmed) && o.Payment?.Method == PaymentMethods.Cash,
            o => Copy(
                o,
                status: OrderStatuses.Completed,
                transition: new OrderTransition { Status = OrderStatuses.Completed, At = now },
                updatedAt: now,
                handover: new OrderHandover { BuyerAt = o.Handover?.BuyerAt ?? now, SellerAt = o.Handover?.SellerAt ?? now })));

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindTransfersToRemindAsync(DateTime reportedBefore, int limit, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            IReadOnlyList<OrderDocument> found = orders
                .Where(o => o.Status == OrderStatuses.Pending && o.Payment is { Method: PaymentMethods.Transfer, ReportedAt: { } at } && at <= reportedBefore)
                .OrderBy(o => o.Payment!.ReportedAt)
                .Take(limit)
                .ToList();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindDeliveriesBetweenAsync(DateTime after, DateTime until, int limit, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            IReadOnlyList<OrderDocument> found = orders
                .Where(o => o.Status == OrderStatuses.Confirmed && o.Delivery.At > after && o.Delivery.At <= until)
                .OrderBy(o => o.Delivery.At)
                .Take(limit)
                .ToList();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<OrderDocument?> MarkArrivedAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken)
    {
        var seller = string.Equals(role, OrderRoles.Seller, StringComparison.Ordinal);
        return Task.FromResult(Change(
            o => Is(o, id) && IsParty(o, userId, role) && o.Status == OrderStatuses.Confirmed
                && (seller ? o.Handover?.SellerArrivedAt : o.Handover?.BuyerArrivedAt) is null,
            o => Copy(o, updatedAt: now, handover: new OrderHandover
            {
                BuyerAt = o.Handover?.BuyerAt,
                SellerAt = o.Handover?.SellerAt,
                BuyerArrivedAt = seller ? o.Handover?.BuyerArrivedAt : now,
                SellerArrivedAt = seller ? now : o.Handover?.SellerArrivedAt,
            })));
    }

    /// <inheritdoc />
    public Task<OrderDocument?> CancelAsync(string id, string userId, string role, string reason, DateTime now, CancellationToken cancellationToken) =>
        Task.FromResult(Change(
            o => Is(o, id) && IsParty(o, userId, role) && IsOpen(o),
            o => Copy(
                o,
                status: OrderStatuses.Cancelled,
                transition: new OrderTransition { Status = OrderStatuses.Cancelled, At = now, Reason = reason },
                updatedAt: now,
                cancellation: new OrderCancellation { By = role, Reason = reason, At = now })));

    /// <inheritdoc />
    public Task<OrderDocument?> ConfirmHandoverAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken) =>
        Task.FromResult(Change(
            o => Is(o, id) && IsParty(o, userId, role) && o.Status == OrderStatuses.Confirmed,
            o =>
            {
                var seller = string.Equals(role, OrderRoles.Seller, StringComparison.Ordinal);
                var handover = new OrderHandover
                {
                    BuyerAt = o.Handover?.BuyerAt ?? (seller ? null : now),
                    SellerAt = o.Handover?.SellerAt ?? (seller ? now : null),
                    BuyerArrivedAt = o.Handover?.BuyerArrivedAt,
                    SellerArrivedAt = o.Handover?.SellerArrivedAt,
                };
                return Copy(o, updatedAt: now, handover: handover);
            }));

    /// <inheritdoc />
    public Task<OrderDocument?> CompleteAsync(string id, DateTime now, CancellationToken cancellationToken) =>
        Task.FromResult(Change(
            o => Is(o, id) && o.Status == OrderStatuses.Confirmed && o.Handover is { BuyerAt: not null, SellerAt: not null },
            o => Copy(o, status: OrderStatuses.Completed, transition: new OrderTransition { Status = OrderStatuses.Completed, At = now }, updatedAt: now)));

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindCompletedByCommunityAsync(string communityId, int limit, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            IReadOnlyList<OrderDocument> found = [.. orders
                .Where(o => o.CommunityId == communityId && o.Status == OrderStatuses.Completed)
                .OrderByDescending(o => o.Id, StringComparer.Ordinal)
                .Take(limit)];
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindConfirmedByUserAsync(string userId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            IReadOnlyList<OrderDocument> found = orders
                .Where(o => (string.Equals(o.BuyerId, userId, StringComparison.Ordinal) || string.Equals(o.SellerId, userId, StringComparison.Ordinal))
                    && o.Status == OrderStatuses.Confirmed)
                .ToList();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<bool> MarkRatedAsync(string id, string userId, string role, DateTime now, CancellationToken cancellationToken) =>
        Task.FromResult(Change(
            o => Is(o, id) && IsParty(o, userId, role) && o.Status == OrderStatuses.Completed && !OrderRatingWindow.Rated(o, role),
            o => Copy(o, ratings: string.Equals(role, OrderRoles.Seller, StringComparison.Ordinal)
                ? new OrderRatings { BuyerAt = o.Ratings?.BuyerAt, SellerAt = now }
                : new OrderRatings { BuyerAt = now, SellerAt = o.Ratings?.SellerAt })) is not null);

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindByBuyerAsync(
        string buyerId,
        IReadOnlyList<string>? statuses,
        string? beforeId,
        int limit,
        CancellationToken cancellationToken)
    {
        lock (gate)
        {
            IReadOnlyList<OrderDocument> found = orders
                .Where(o => string.Equals(o.BuyerId, buyerId, StringComparison.Ordinal)
                    && (statuses is null || statuses.Contains(o.Status, StringComparer.Ordinal))
                    && (beforeId is null || string.CompareOrdinal(o.Id, beforeId) < 0))
                .OrderByDescending(o => o.Id, StringComparer.Ordinal)
                .Take(limit)
                .ToList();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OrderDocument>> FindSalesAsync(string sellerId, string? beforeId, int limit, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            IReadOnlyList<OrderDocument> found = orders
                .Where(o => string.Equals(o.SellerId, sellerId, StringComparison.Ordinal)
                    && o.Status == OrderStatuses.Completed
                    && (beforeId is null || string.CompareOrdinal(o.Id, beforeId) < 0))
                .OrderByDescending(o => o.Id, StringComparer.Ordinal)
                .Take(limit)
                .ToList();
            return Task.FromResult(found);
        }
    }

    /// <inheritdoc />
    public Task<(long Count, long TotalCents)> SalesSummaryAsync(string sellerId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var sales = orders
                .Where(o => string.Equals(o.SellerId, sellerId, StringComparison.Ordinal) && o.Status == OrderStatuses.Completed)
                .ToList();
            return Task.FromResult(((long)sales.Count, sales.Sum(o => o.Item.TotalCents)));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyCollection<string>> SoldProductIdsAsync(string sellerId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            IReadOnlyCollection<string> ids = orders
                .Where(o => string.Equals(o.SellerId, sellerId, StringComparison.Ordinal) && o.Status == OrderStatuses.Completed)
                .Select(o => o.Item.ProductId)
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            return Task.FromResult(ids);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, long>> CountByBuyerAsync(string buyerId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            IReadOnlyDictionary<string, long> counts = orders
                .Where(o => string.Equals(o.BuyerId, buyerId, StringComparison.Ordinal))
                .GroupBy(o => o.Status, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.LongCount(), StringComparer.Ordinal);
            return Task.FromResult(counts);
        }
    }

    /// <inheritdoc />
    public Task<bool> HasOpenForProductAsync(string productId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            return Task.FromResult(orders.Exists(o => string.Equals(o.Item.ProductId, productId, StringComparison.Ordinal) && IsOpen(o)));
        }
    }

    /// <inheritdoc />
    public Task<(long AsBuyer, long AsSeller)> CountOpenByUserAsync(string userId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            return Task.FromResult<(long, long)>((
                orders.LongCount(o => string.Equals(o.BuyerId, userId, StringComparison.Ordinal) && IsOpen(o)),
                orders.LongCount(o => string.Equals(o.SellerId, userId, StringComparison.Ordinal) && IsOpen(o))));
        }
    }

    /// <inheritdoc />
    public Task<long> ReleaseAccountAsync(string userId, string replacementName, DateTime now, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            long cancelled = 0;
            for (var i = 0; i < orders.Count; i++)
            {
                var o = orders[i];
                var buyer = string.Equals(o.BuyerId, userId, StringComparison.Ordinal);
                var seller = string.Equals(o.SellerId, userId, StringComparison.Ordinal);
                if (!buyer && !seller)
                {
                    continue;
                }

                var cancel = IsOpen(o);
                cancelled += cancel ? 1 : 0;
                orders[i] = Copy(
                    o,
                    status: cancel ? OrderStatuses.Cancelled : null,
                    transition: cancel ? new OrderTransition { Status = OrderStatuses.Cancelled, At = now, Reason = CancelReasons.AccountDeleted } : null,
                    cancellation: cancel ? new OrderCancellation { By = OrderRoles.System, Reason = CancelReasons.AccountDeleted, At = now } : null,
                    updatedAt: cancel ? now : null,
                    buyerName: buyer ? replacementName : null,
                    sellerName: seller ? replacementName : null);
            }

            return Task.FromResult(cancelled);
        }
    }

    private static bool IsOpen(OrderDocument order) => OrderStatuses.Open.Contains(order.Status);

    private static bool Is(OrderDocument order, string id) => string.Equals(order.Id, id, StringComparison.Ordinal);

    private static bool IsSellers(OrderDocument order, string id, string sellerId, string status) =>
        Is(order, id) && string.Equals(order.SellerId, sellerId, StringComparison.Ordinal) && order.Status == status;

    // Copia del pago con los cambios de HU-55 (los campos que no se pasan se conservan).
    private static OrderPayment Pay(
        OrderPayment p,
        string? reference = null,
        DateTime? reportedAt = null,
        DateTime? notReceivedAt = null,
        DateTime? validatedAt = null,
        string? deliveryCode = null,
        int? codeAttempts = null,
        bool clearNotReceived = false) => new()
        {
            Method = p.Method,
            ChosenAt = p.ChosenAt,
            Reference = reference ?? p.Reference,
            ReportedAt = reportedAt ?? p.ReportedAt,
            NotReceivedAt = clearNotReceived ? null : notReceivedAt ?? p.NotReceivedAt,
            ValidatedAt = validatedAt ?? p.ValidatedAt,
            DeliveryCode = deliveryCode ?? p.DeliveryCode,
            CodeAttempts = codeAttempts ?? p.CodeAttempts,
        };

    private static bool IsParty(OrderDocument order, string userId, string role) =>
        string.Equals(role, OrderRoles.Seller, StringComparison.Ordinal)
            ? string.Equals(order.SellerId, userId, StringComparison.Ordinal)
            : string.Equals(order.BuyerId, userId, StringComparison.Ordinal);

    // Un cambio con su condicion bajo el candado (como el filtro de un FindOneAndUpdate).
    private OrderDocument? Change(Func<OrderDocument, bool> when, Func<OrderDocument, OrderDocument> change)
    {
        lock (gate)
        {
            var i = orders.FindIndex(o => when(o));
            if (i < 0)
            {
                return null;
            }

            orders[i] = change(orders[i]);
            return orders[i];
        }
    }

    private static OrderDocument Copy(
        OrderDocument o,
        OrderPayment? payment = null,
        string? status = null,
        OrderTransition? transition = null,
        DateTime? updatedAt = null,
        string? buyerName = null,
        string? sellerName = null,
        OrderHandover? handover = null,
        OrderCancellation? cancellation = null,
        OrderRatings? ratings = null) => new()
        {
            Id = o.Id,
            CommunityId = o.CommunityId,
            Number = o.Number,
            BuyerId = o.BuyerId,
            SellerId = o.SellerId,
            BuyerName = buyerName ?? o.BuyerName,
            SellerName = sellerName ?? o.SellerName,
            ConversationId = o.ConversationId,
            Item = o.Item,
            Delivery = o.Delivery,
            Payment = payment ?? o.Payment,
            Handover = handover ?? o.Handover,
            Ratings = ratings ?? o.Ratings,
            Cancellation = cancellation ?? o.Cancellation,
            Status = status ?? o.Status,
            History = transition is null ? o.History : [.. o.History, transition],
            CreatedAt = o.CreatedAt,
            UpdatedAt = updatedAt ?? o.UpdatedAt,
            SchemaVersion = o.SchemaVersion,
        };

    /// <inheritdoc />
    public Task<OrderUsage> UsageAsync(string communityId, DateTime from, DateTime to, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var done = orders.Where(o => o.CommunityId == communityId && OrderUsageRules.CompletedIn(o, from, to)).ToList();
            return Task.FromResult(new OrderUsage(done.Count, done.Sum(o => (long)o.Item.Quantity), done.Count(o => o.Item.Source == OrderSources.Offer)));
        }
    }

    /// <inheritdoc />
    public Task<long> CountConversationsWithOrdersAsync(IReadOnlyCollection<string> conversationIds, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            return Task.FromResult((long)orders.Where(o => conversationIds.Contains(o.ConversationId)).Select(o => o.ConversationId).Distinct(StringComparer.Ordinal).Count());
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<(string ProductId, DateTime CompletedAt)>> CompletedForProductsAsync(IReadOnlyCollection<string> productIds, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            return Task.FromResult<IReadOnlyList<(string ProductId, DateTime CompletedAt)>>([.. orders
                .Where(o => o.Status == OrderStatuses.Completed && o.Item.ProductId is { } id && productIds.Contains(id))
                .Select(o => (o.Item.ProductId!, OrderUsageRules.CompletedAt(o)))]);
        }
    }
}

/// <summary>Puntos de entrega en memoria, con la misma semilla que db/014-pedidos.js.</summary>
internal sealed class InMemoryMeetingPointRepository : IMeetingPointRepository
{
    /// <summary>Los edificios de la UTTT, en su orden, con las carreras de cada uno.</summary>
    public static readonly IReadOnlyList<(string Slug, string Name, string[] Careers)> Seed =
    [
        ("biblioteca", "Biblioteca", []),
        ("cafeteria", "Cafetería", []),
        ("contaduria", "Contaduría", ["tsu-contaduria", "tsu-administracion-capital-humano", "tsu-administracion-proyectos", "lic-contaduria", "lic-capital-humano", "lic-negocios-proyectos"]),
        ("desarrollo-negocios", "Desarrollo de Negocios", ["tsu-negocios-ventas", "tsu-negocios-mercadotecnia", "tsu-logistica-transporte", "tsu-logistica-suministros", "lic-mercadotecnia", "lic-redes-logisticas"]),
        ("idiomas", "Idiomas", []),
        ("mantenimiento", "Mantenimiento", ["tsu-mantenimiento-industrial", "tsu-mantenimiento-maquinaria", "tsu-mantenimiento-soldadura", "ing-mantenimiento-industrial"]),
        ("mecatronica", "Mecatrónica", ["tsu-mecatronica-instalaciones", "tsu-mecatronica-robotica", "tsu-mecatronica-automatizacion", "ing-mecatronica"]),
        ("multimedios", "Multimedios", []),
        ("procesos-industriales", "Procesos Industriales", ["tsu-procesos-manufactura", "tsu-plantas-hidrocarburos", "ing-procesos-industriales", "ing-plantas-industriales"]),
        ("quimica", "Química", ["tsu-energias-renovables-solar", "tsu-quimica-industrial", "tsu-quimica-ambiental", "tsu-nanotecnologia-materiales", "ing-energias-renovables", "ing-quimica", "ing-nanotecnologia", "ing-ambiental"]),
        ("rectoria", "Rectoría", []),
        ("tecnologias-informacion", "Tecnologías de la Información", ["tsu-ti-software", "tsu-ti-entornos-virtuales", "tsu-ti-redes", "ing-software", "ing-entornos-virtuales", "ing-redes-ciberseguridad"]),
        ("villas-universitarias", "Villas Universitarias", []),
        ("vinculacion", "Vinculación", []),
    ];

    private readonly MeetingPointDocument[] points = Seed
        .Select((p, i) => new MeetingPointDocument
        {
            Id = (i + 1).ToString("x24", System.Globalization.CultureInfo.InvariantCulture),
            CommunityId = InMemoryCommunityRepository.UtttId,
            Slug = p.Slug,
            Name = p.Name,
            CareerSlugs = p.Careers,
            Order = i + 1,
        })
        .ToArray();

    /// <inheritdoc />
    public Task<IReadOnlyList<MeetingPointDocument>> ListActiveAsync(string communityId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MeetingPointDocument>>(
            points.Where(p => p.Active && string.Equals(p.CommunityId, communityId, StringComparison.Ordinal)).OrderBy(p => p.Order).ToList());
}

/// <summary>El numero visible de los pedidos (<c>MS-NNNN</c>).</summary>
/// <summary>HU-42: cuando se completo un pedido (su transicion a <c>completed</c>).</summary>
internal static class OrderUsageRules
{
    /// <summary>Si se completo dentro del periodo.</summary>
    /// <param name="order">El pedido.</param>
    /// <param name="from">Inicio (UTC, inclusivo).</param>
    /// <param name="to">Fin (UTC, exclusivo).</param>
    /// <returns><c>true</c> si se completo en el periodo.</returns>
    public static bool CompletedIn(OrderDocument order, DateTime from, DateTime to)
    {
        ArgumentNullException.ThrowIfNull(order);
        return order.Status == OrderStatuses.Completed && order.History.Any(h => h.Status == OrderStatuses.Completed && h.At >= from && h.At < to);
    }

    /// <summary>La fecha en que se completo (la ultima vez que paso a <c>completed</c>).</summary>
    /// <param name="order">El pedido completado.</param>
    /// <returns>La fecha, o la ultima actualizacion si no hay historia.</returns>
    public static DateTime CompletedAt(OrderDocument order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return order.History.LastOrDefault(h => h.Status == OrderStatuses.Completed)?.At ?? order.UpdatedAt;
    }
}

internal static class OrderNumbers
{
    /// <summary>El primer numero de cada campus.</summary>
    public const int First = 1001;

    /// <summary>El documento de <c>counters</c> de un campus.</summary>
    /// <param name="communityId">Campus.</param>
    /// <returns>El id.</returns>
    public static string CounterId(string communityId) => "orders:" + communityId;

    /// <summary>Como se muestra.</summary>
    /// <param name="number">El consecutivo.</param>
    /// <returns><c>MS-1001</c>.</returns>
    public static string Display(int number) => "MS-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
