#nullable enable

using System.Text.Json;
using MareSynchronosServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UmbraSync.API.Data;
using UmbraSync.API.Data.Enum;
using UmbraSync.API.Dto.User;

namespace MareSynchronosServer.Controllers;

/// <summary>
/// Profils RP (par personnage) et HRP (par UID) depuis Ashfall Connect. Les écritures passent par
/// <see cref="ProfileService"/>, le même code que <c>UserSetProfile</c> et <c>UserDeleteRpProfile</c> du hub :
/// verrouillage d'un profil signalé ou désactivé, validation des images et notifications identiques au jeu.
/// Les longueurs reprennent celles de l'éditeur du plugin (EditProfileUi).
/// </summary>
public sealed partial class ConnectController
{
    private const int MaxRpNameLength = ProfileService.MaxRpNameLength;
    private const int MaxRpShortLength = ProfileService.MaxRpShortLength;
    private const int MaxRpLongLength = ProfileService.MaxRpLongLength;
    private const int MaxRpAdditionalInfoLength = ProfileService.MaxRpAdditionalInfoLength;
    private const int MaxCustomFieldNameLength = ProfileService.MaxCustomFieldNameLength;
    private const int MaxCustomFieldValueLength = ProfileService.MaxCustomFieldValueLength;
    private const int MaxCustomFieldSectionLength = ProfileService.MaxCustomFieldSectionLength;
    private const int MaxCustomFieldsPerSection = ProfileService.MaxCustomFieldsPerSection;
    private const int MaxNamedCustomFieldSections = ProfileService.MaxNamedCustomFieldSections;
    private const int MaxHrpDescriptionLength = ProfileService.MaxHrpDescriptionLength;

    public sealed record RpProfileDto(
        string CharacterName,
        uint WorldId,
        string? RpFirstName,
        string? RpLastName,
        string? RpTitle,
        string? RpAge,
        string? RpRace,
        string? RpEthnicity,
        string? RpHeight,
        string? RpBuild,
        string? RpResidence,
        string? RpOccupation,
        string? RpAffiliation,
        string? RpAlignment,
        string? RpAdditionalInfo,
        string? RpCustomFields,
        string? RpNameColor,
        bool IsRpNSFW,
        byte RpLevel,
        string? Visibility = null,
        string? Locked = null,
        bool HasPortrait = false,
        bool HasBanner = false);

    public sealed record RpImagesDto(string? PortraitBase64, string? BannerBase64);
    public sealed record RpImagesRequest(string? PortraitBase64, string? BannerBase64);

    public sealed record HrpProfileDto(string? Description, bool IsNsfw, string? PictureBase64, string? Locked);
    public sealed record HrpProfileRequest(string? Description, bool? IsNsfw, string? PictureBase64);

    private static string VisibilityToWire(RpProfileVisibility v) => v switch
    {
        RpProfileVisibility.Hidden => "hidden",
        RpProfileVisibility.PairsOnly => "pairs",
        RpProfileVisibility.Public => "public",
        _ => "pairs_syncshells",
    };

    private static RpProfileVisibility? VisibilityFromWire(string? v) => v switch
    {
        "hidden" => RpProfileVisibility.Hidden,
        "pairs" => RpProfileVisibility.PairsOnly,
        "pairs_syncshells" => RpProfileVisibility.PairsAndSyncshell,
        "public" => RpProfileVisibility.Public,
        _ => null,
    };

    private static string? LockToWire(ProfileLock l) => l switch
    {
        ProfileLock.Flagged => "flagged",
        ProfileLock.Disabled => "disabled",
        _ => null,
    };

    private ObjectResult Locked(ProfileLock l)
        => StatusCode(StatusCodes.Status403Forbidden, new { error = "profile_locked", reason = LockToWire(l) });

    private static bool IsValidKey(string uid, uint worldId, string characterName)
        => !string.IsNullOrWhiteSpace(uid) && !string.IsNullOrWhiteSpace(characterName) && worldId != 0;

    /// Chaîne vide plutôt que null : pour le service, null veut dire « inchangé », et le portail envoie la fiche entière.
    private static string Clip(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        var t = s.Trim();
        return t.Length <= max ? t : t[..max];
    }

    [HttpGet("rp-profile/{uid}/{worldId:int}/{characterName}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> GetRpProfile(string uid, uint worldId, string characterName, CancellationToken ct)
    {
        var profile = await _db.CharacterRpProfiles
            .AsNoTracking()
            .Where(p => p.UserUID == uid && p.CharacterName == characterName && p.WorldId == worldId)
            .Select(p => new
            {
                p.RpFirstName, p.RpLastName, p.RpTitle, p.RpAge, p.RpRace, p.RpEthnicity, p.RpHeight, p.RpBuild,
                p.RpResidence, p.RpOccupation, p.RpAffiliation, p.RpAlignment, p.RpAdditionalInfo,
                p.RpCustomFields, p.RpNameColor, p.IsRpNSFW, p.RpLevel, p.Visibility,
                HasPortrait = p.RpProfilePictureBase64 != null && p.RpProfilePictureBase64 != "",
                HasBanner = p.RpBannerBase64 != null && p.RpBannerBase64 != "",
            })
            .SingleOrDefaultAsync(ct);
        var locked = LockToWire(await _profiles.GetLockAsync(uid, ct));

        if (profile is null)
            return Ok(new RpProfileDto(characterName, worldId, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, 0,
                VisibilityToWire(RpProfileVisibility.PairsAndSyncshell), locked));

        return Ok(new RpProfileDto(
            characterName, worldId,
            profile.RpFirstName, profile.RpLastName, profile.RpTitle,
            profile.RpAge, profile.RpRace, profile.RpEthnicity,
            profile.RpHeight, profile.RpBuild, profile.RpResidence,
            profile.RpOccupation, profile.RpAffiliation, profile.RpAlignment,
            profile.RpAdditionalInfo, profile.RpCustomFields, profile.RpNameColor,
            profile.IsRpNSFW, profile.RpLevel,
            VisibilityToWire(profile.Visibility), locked, profile.HasPortrait, profile.HasBanner));
    }

    [HttpPut("rp-profile/{uid}/{worldId:int}/{characterName}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> PutRpProfile(string uid, uint worldId, string characterName,
        [FromBody] RpProfileDto body, CancellationToken ct)
    {
        if (!IsValidKey(uid, worldId, characterName)) return BadRequest(new { error = "invalid_key" });

        RpProfileVisibility? visibility = null;
        if (body.Visibility != null)
        {
            visibility = VisibilityFromWire(body.Visibility);
            if (visibility == null) return BadRequest(new { error = "invalid_visibility" });
        }

        var color = body.RpNameColor?.Trim() ?? string.Empty;
        if (color.Length > 0 && !IsHexColor(color)) return BadRequest(new { error = "invalid_color" });

        var dto = new UserProfileDto(new UserData(uid), false, null, null, null,
            RpFirstName: Clip(body.RpFirstName, MaxRpNameLength),
            RpLastName: Clip(body.RpLastName, MaxRpNameLength),
            RpTitle: Clip(body.RpTitle, MaxRpLongLength),
            RpAge: Clip(body.RpAge, MaxRpShortLength),
            RpRace: Clip(body.RpRace, MaxRpShortLength),
            RpEthnicity: Clip(body.RpEthnicity, MaxRpShortLength),
            RpHeight: Clip(body.RpHeight, MaxRpShortLength),
            RpBuild: Clip(body.RpBuild, MaxRpLongLength),
            RpResidence: Clip(body.RpResidence, MaxRpLongLength),
            RpOccupation: Clip(body.RpOccupation, MaxRpLongLength),
            RpAffiliation: Clip(body.RpAffiliation, MaxRpLongLength),
            RpAlignment: Clip(body.RpAlignment, MaxRpLongLength),
            RpAdditionalInfo: Clip(body.RpAdditionalInfo, MaxRpAdditionalInfoLength),
            RpNameColor: color.Length == 0 ? string.Empty : (color[0] == '#' ? color : "#" + color).ToUpperInvariant(),
            RpCustomFields: NormalizeCustomFields(body.RpCustomFields),
            IsRpNSFW: body.IsRpNSFW,
            RpLevel: body.RpLevel <= 3 ? body.RpLevel : (byte)0,
            CharacterName: characterName,
            WorldId: worldId,
            RpVisibility: visibility);

        var result = await _profiles.UpdateAsync(dto, ct);
        return result.Lock != ProfileLock.None ? Locked(result.Lock) : NoContent();
    }

    [HttpDelete("rp-profile/{uid}/{worldId:int}/{characterName}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> DeleteRpProfile(string uid, uint worldId, string characterName, CancellationToken ct)
    {
        if (!IsValidKey(uid, worldId, characterName)) return BadRequest(new { error = "invalid_key" });

        return await _profiles.DeleteRpProfileAsync(new UserData(uid), characterName, worldId, ct)
            ? NoContent()
            : NotFound(new { error = "not_found" });
    }

    [HttpGet("rp-images/{uid}/{worldId:int}/{characterName}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> GetRpImages(string uid, uint worldId, string characterName, CancellationToken ct)
    {
        var images = await _db.CharacterRpProfiles
            .AsNoTracking()
            .Where(p => p.UserUID == uid && p.CharacterName == characterName && p.WorldId == worldId)
            .Select(p => new RpImagesDto(p.RpProfilePictureBase64, p.RpBannerBase64))
            .SingleOrDefaultAsync(ct);
        return Ok(images ?? new RpImagesDto(null, null));
    }

    /// null = inchangé, chaîne vide = retirer. Le portail envoie une image déjà recadrée et ré-encodée ;
    /// elle est revalidée ici exactement comme une image venue du jeu.
    [HttpPut("rp-images/{uid}/{worldId:int}/{characterName}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> PutRpImages(string uid, uint worldId, string characterName,
        [FromBody] RpImagesRequest body, CancellationToken ct)
    {
        if (!IsValidKey(uid, worldId, characterName)) return BadRequest(new { error = "invalid_key" });
        if (body.PortraitBase64 == null && body.BannerBase64 == null) return BadRequest(new { error = "invalid" });

        var dto = new UserProfileDto(new UserData(uid), false, null, null, null,
            RpProfilePictureBase64: body.PortraitBase64,
            RpBannerBase64: body.BannerBase64,
            CharacterName: characterName,
            WorldId: worldId);

        var result = await _profiles.UpdateAsync(dto, ct);
        if (result.Lock != ProfileLock.None) return Locked(result.Lock);
        return result.Warnings.Count > 0
            ? UnprocessableEntity(new { error = "image_rejected" })
            : NoContent();
    }

    [HttpGet("hrp-profile/{uid}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> GetHrpProfile(string uid, CancellationToken ct)
    {
        var hrp = await _db.UserProfileData.AsNoTracking().SingleOrDefaultAsync(u => u.UserUID == uid, ct);
        var locked = hrp == null ? null
            : LockToWire(hrp.ProfileDisabled ? ProfileLock.Disabled : hrp.FlaggedForReport ? ProfileLock.Flagged : ProfileLock.None);
        return Ok(new HrpProfileDto(hrp?.UserDescription, hrp?.IsNSFW ?? false,
            string.IsNullOrEmpty(hrp?.Base64ProfileImage) ? null : hrp.Base64ProfileImage, locked));
    }

    [HttpPut("hrp-profile/{uid}")]
    [Authorize(Policy = "ConnectIncoming")]
    public async Task<IActionResult> PutHrpProfile(string uid, [FromBody] HrpProfileRequest body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(uid)) return BadRequest(new { error = "invalid_key" });
        if (body.Description == null && body.IsNsfw == null && body.PictureBase64 == null) return BadRequest(new { error = "invalid" });

        var description = body.Description == null ? null : Clip(body.Description, MaxHrpDescriptionLength);
        var dto = new UserProfileDto(new UserData(uid), false, body.IsNsfw, body.PictureBase64, description);

        var result = await _profiles.UpdateAsync(dto, ct);
        if (result.Lock != ProfileLock.None) return Locked(result.Lock);
        return result.Warnings.Count > 0
            ? UnprocessableEntity(new { error = "image_rejected" })
            : NoContent();
    }

    private static bool IsHexColor(string s)
    {
        var span = s.AsSpan();
        if (span.Length > 0 && span[0] == '#') span = span[1..];
        return span.Length == 6 && uint.TryParse(span, System.Globalization.NumberStyles.HexNumber, null, out _);
    }

    /// Mêmes règles que l'éditeur du plugin (RpCustomFieldGroups) : catégorie de 30 caractères, 10 champs
    /// par catégorie, 6 catégories nommées en plus de « Détails du personnage » (catégorie vide).
    /// Renvoie "[]" quand il n'y a rien : chaîne non nulle, donc la liste est bien vidée.
    private static string NormalizeCustomFields(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "[]";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return "[]";

            var items = new List<RpCustomField>();
            var perSection = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                var name = Clip(TryStr(el, "Name") ?? TryStr(el, "name"), MaxCustomFieldNameLength);
                var value = Clip(TryStr(el, "Value") ?? TryStr(el, "value"), MaxCustomFieldValueLength);
                if (name.Length == 0 && value.Length == 0) continue;

                var section = Clip(TryStr(el, "Section") ?? TryStr(el, "section"), MaxCustomFieldSectionLength);
                perSection.TryGetValue(section, out var count);
                if (count == 0 && section.Length > 0 && perSection.Keys.Count(k => k.Length > 0) >= MaxNamedCustomFieldSections) continue;
                if (count >= MaxCustomFieldsPerSection) continue;
                perSection[section] = count + 1;

                items.Add(new RpCustomField { Name = name, Value = value, Order = items.Count, Section = section });
            }
            return JsonSerializer.Serialize(items);
        }
        catch (JsonException) { return "[]"; }

        static string? TryStr(JsonElement el, string key) =>
            el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
