using Musubi.Api.Modules.Notifications;

namespace UnitTest.Notifications;

/// <summary>SCRUM-130: el titulo de un aviso dice de que producto o solicitud se trata, sin repetirlo y sin pasarse de largo.</summary>
public sealed class NoticeTitlesTests
{
    [Theory]
    [InlineData("Ana", "Calculadora Casio fx-991ES Plus", "Ana · Calculadora Casio fx-991ES Plus")]
    [InlineData("Ana", null, "Ana")]
    [InlineData("Ana", "   ", "Ana")]
    [InlineData("Luis apartó tu Juego de escuadras", "juego de escuadras", "Luis apartó tu Juego de escuadras")]
    [InlineData("Pedido cancelado", "  Bata talla M  ", "Pedido cancelado · Bata talla M")]
    public void WithContext_AddsTheProductOnce(string title, string? context, string expected) =>
        Assert.Equal(expected, NoticeTitles.WithContext(title, context));

    [Fact]
    public void ALongContext_IsCutWithAnEllipsis()
    {
        var title = NoticeTitles.WithContext("Ana", new string('a', 60));

        Assert.Equal("Ana · " + new string('a', NoticeTitles.ContextLength - 1) + "…", title);
    }
}
