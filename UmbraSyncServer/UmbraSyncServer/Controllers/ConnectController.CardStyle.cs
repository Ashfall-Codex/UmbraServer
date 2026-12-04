#nullable enable

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MareSynchronosServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UmbraSync.API.Data;
using UmbraSync.API.Dto.User;

namespace MareSynchronosServer.Controllers;

/// <summary>
/// Apparence de la fiche RP (<c>RpCardStyle</c>) depuis Ashfall Connect. Le format et les bornes reprennent
/// <c>ProfileCardStyle</c> du plugin : mêmes noms JSON, mêmes valeurs par défaut, même normalisation. Le JSON
/// stocké est donc celui qu'écrirait le jeu, et le style par défaut est stocké vide.
/// </summary>
public sealed partial class ConnectController
{
    // ProfileBackgrounds du plugin : textures de plaques d'aventurier connues.
    private static readonly HashSet<int> KnownCardBackgrounds =
    [
        193720, 193743, 193666, 193010,
        193770, 193773, 193723, 193724, 193731, 193733,
        193713, 193714, 193721,
    ];

    // ProfileHeadingStyles du plugin ; « diamonds » est le défaut et se stocke null.
    private static readonly HashSet<string> KnownCardHeadings = new(StringComparer.OrdinalIgnoreCase)
    {
        "rule", "double", "underline", "editorial", "dashes", "milestones",
        "diamonds", "hollow", "stars", "pearls", "trefoil", "chevrons", "scrolls", "waves",
        "brackets", "parens", "cartouche", "band",
    };

    public sealed record CardStyleDto
    {
        [JsonPropertyName("accentColor")] public string? AccentColor { get; init; }
        [JsonPropertyName("textColor")] public string? TextColor { get; init; }
        [JsonPropertyName("bannerOpacity")] public float BannerOpacity { get; init; } = 0.5f;
        [JsonPropertyName("fadeEdges")] public bool FadeEdges { get; init; } = true;
        [JsonPropertyName("fadeRadius")] public float FadeRadius { get; init; } = 0.5f;
        [JsonPropertyName("background")] public int Background { get; init; }
        [JsonPropertyName("backgroundDimming")] public float BackgroundDimming { get; init; }
        [JsonPropertyName("backgroundFade")] public bool BackgroundFade { get; init; } = true;
        [JsonPropertyName("backgroundVeil")] public float BackgroundVeil { get; init; } = 0.4f;
        [JsonPropertyName("sheetTitleColor")] public string? SheetTitleColor { get; init; }
        [JsonPropertyName("sheetLabelColor")] public string? SheetLabelColor { get; init; }
        [JsonPropertyName("sheetTextColor")] public string? SheetTextColor { get; init; }
        [JsonPropertyName("justifyCustomFields")] public bool JustifyCustomFields { get; init; }
        [JsonPropertyName("heading")] public string? Heading { get; init; }
        [JsonPropertyName("upperHeadings")] public bool UpperHeadings { get; init; }

        public static CardStyleDto Default { get; } = new();

        public CardStyleDto Normalized() => this with
        {
            AccentColor = HexOrNull(AccentColor),
            TextColor = HexOrNull(TextColor),
            BannerOpacity = Bound(BannerOpacity, 0.1f, 1f, 0.5f),
            FadeRadius = Bound(FadeRadius, 0f, 0.9f, 0.5f),
            Background = KnownCardBackgrounds.Contains(Background) ? Background : 0,
            BackgroundDimming = Bound(BackgroundDimming, 0f, 0.9f, 0f),
            BackgroundVeil = Bound(BackgroundVeil, 0f, 0.9f, 0.4f),
            SheetTitleColor = HexOrNull(SheetTitleColor),
            SheetLabelColor = HexOrNull(SheetLabelColor),
            SheetTextColor = HexOrNull(SheetTextColor),
            Heading = Heading is { } h && KnownCardHeadings.Contains(h) && !h.Equals("diamonds", StringComparison.OrdinalIgnoreCase)
                ? h.ToLowerInvariant()
                : null,
        };

        public static CardStyleDto Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > ProfileService.MaxRpCardStyleLength) return Default;
            try
            {
                return JsonSerializer.Deserialize<CardStyleDto>(json)?.Normalized() ?? Default;
            }
            catch (JsonException)
            {
                return Default;
            }
        }

        public string Serialize()
        {
            var normalized = Normalized();
            return normalized == Default ? string.Empty : JsonSerializer.Serialize(normalized);
        }

        private static string? HexOrNull(string? value)
            => value is { Length: 7 } && value[0] == '#'
               && uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _)
                ? value.ToUpperInvariant()
                : null;

        private static float Bound(float value, float min, float max, float fallback)
            => float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
    }

    public sealed record CardStyleResponse(CardStyleDto Style, bool IsDefault, string? Locked);

    [HttpGet("rp-card-style/{uid}/{worldId:int}/{characterName}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> GetRpCardStyle(string uid, uint worldId, string characterName, CancellationToken ct)
    {
        var raw = await _db.CharacterRpProfiles
            .AsNoTracking()
            .Where(p => p.UserUID == uid && p.CharacterName == characterName && p.WorldId == worldId)
            .Select(p => p.RpCardStyle)
            .SingleOrDefaultAsync(ct);
        var style = CardStyleDto.Parse(raw);
        var locked = LockToWire(await _profiles.GetLockAsync(uid, ct));
        return Ok(new CardStyleResponse(style, style == CardStyleDto.Default, locked));
    }

    [HttpPut("rp-card-style/{uid}/{worldId:int}/{characterName}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> PutRpCardStyle(string uid, uint worldId, string characterName,
        [FromBody] CardStyleDto? body, CancellationToken ct)
    {
        if (!IsValidKey(uid, worldId, characterName)) return BadRequest(new { error = "invalid_key" });

        var dto = new UserProfileDto(new UserData(uid), false, null, null, null,
            RpCardStyle: (body ?? CardStyleDto.Default).Serialize(),
            CharacterName: characterName,
            WorldId: worldId);

        var result = await _profiles.UpdateAsync(dto, ct);
        if (result.Lock != ProfileLock.None) return Locked(result.Lock);
        return result.Warnings.Count > 0
            ? UnprocessableEntity(new { error = "style_rejected" })
            : NoContent();
    }
}
