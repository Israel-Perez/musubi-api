using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Musubi.Api.Platform.Realtime;

/// <summary>Lo que cambio (SCRUM-130): la app vuelve a pedir ese recurso sin que la persona recargue.</summary>
internal static class LiveChangeTypes
{
    /// <summary>Un pedido (estado, pago, entrega, "Ya llegué").</summary>
    public const string Order = "order";

    /// <summary>Un apartado (verificado, entregado, cancelado o vencido).</summary>
    public const string Reservation = "reservation";
}

/// <summary>El aviso en tiempo real de un cambio: solo el tipo y los ids, nunca el contenido (la app lo vuelve a pedir con su sesion).</summary>
/// <param name="Type">Ver <see cref="LiveChangeTypes"/>.</param>
/// <param name="Id">El recurso que cambio.</param>
/// <param name="ConversationId">La conversacion del recurso, si tiene (el aviso del pedido en el chat).</param>
internal sealed record LiveChange(string Type, string Id, string? ConversationId);

/// <summary>
/// Avisos en tiempo real de cambios (SCRUM-130). Lo implementa el hub del chat (M-07, <c>/hubs/chat</c>, evento
/// <c>changed</c>); los modulos solo conocen este contrato. Nunca falla hacia quien lo llama: si el backplane no
/// responde, la app ve el cambio al volver a abrir la pantalla.
/// </summary>
internal interface ILiveUpdates
{
    /// <summary>Avisa a estas personas que algo suyo cambio.</summary>
    /// <param name="userIds">Ids de las personas (las dos partes de un pedido).</param>
    /// <param name="change">Que cambio.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Tarea.</returns>
    Task ChangedAsync(IReadOnlyCollection<string> userIds, LiveChange change, CancellationToken cancellationToken);
}
