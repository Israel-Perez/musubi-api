using System.Text.RegularExpressions;
using Musubi.Api.Modules.Chat;
using Musubi.Api.Modules.Listings;
using Musubi.Api.Modules.Profiles;
using UnitTest.Common;

namespace UnitTest.Platform;

/// <summary>
/// HU-46 y HU-65: eliminar una cuenta borra sus fotos por prefijo (<c>DeletePrefixAsync</c>, que lista con
/// <c>ListObjectsV2</c>). En AWS eso necesita <c>s3:ListBucket</c> sobre cada prefijo, y el permiso vive en
/// <c>infra/stack/iam.tf</c>, donde las pruebas en memoria no llegan. El 01-Dic-2026 faltaba <c>chat/</c> y eliminar
/// una cuenta con conversaciones respondia 500: esta prueba compara los prefijos del permiso con los del codigo.
/// </summary>
public sealed partial class MediaIamTests
{
    private static IReadOnlyList<string> ListablePrefixes()
    {
        var iam = File.ReadAllText(Path.Combine(RepoPaths.Root, "infra", "stack", "iam.tf"));
        var statement = ListStatement().Match(iam);
        Assert.True(statement.Success, "No se encontro el statement ListarImagenes en infra/stack/iam.tf");
        return [.. Quoted().Matches(statement.Groups["values"].Value).Select(m => m.Groups[1].Value.TrimEnd('*'))];
    }

    public static TheoryData<string, string> DeletedPrefixes() => new()
    {
        { "publicaciones (HU-06)", ListingService.PhotoPrefix("6716a0000000000000000001") },
        { "foto de perfil (HU-04)", ProfileService.AvatarPrefix("6716a0000000000000000001") },
        { "fotos del chat (HU-65)", ChatService.PhotoKey("6716a0000000000000000002", "foto")[..^"foto.webp".Length] },
    };

    [Theory]
    [MemberData(nameof(DeletedPrefixes))]
    public void EveryPrefixDeletedWithTheAccount_CanBeListedInAws(string what, string prefix)
    {
        var allowed = ListablePrefixes();

        Assert.True(
            allowed.Any(p => prefix.StartsWith(p, StringComparison.Ordinal)),
            $"{what}: '{prefix}' no esta en s3:ListBucket de infra/stack/iam.tf ({string.Join(", ", allowed)})");
    }

    [GeneratedRegex("""sid\s*=\s*"ListarImagenes"(?<body>.*?)values\s*=\s*\[(?<values>[^\]]*)\]""", RegexOptions.Singleline)]
    private static partial Regex ListStatement();

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex Quoted();
}
