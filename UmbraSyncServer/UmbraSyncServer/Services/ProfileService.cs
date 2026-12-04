#nullable enable

using System.Text.Json;
using MareSynchronosServer.Utils;
using MareSynchronosShared.Data;
using MareSynchronosShared.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis.Extensions.Core.Abstractions;
using UmbraSync.API.Data;
using UmbraSync.API.Data.Enum;
using UmbraSync.API.Dto.User;
using UmbraSync.API.SignalR;

namespace MareSynchronosServer.Services;

public enum ProfileLock
{
    None,
    Flagged,
    Disabled,
}

public enum ProfileWarning
{
    HrpPictureRejected,
    RpPictureRejected,
    RpBannerRejected,
    RpCardStyleRejected,
}

public sealed record ProfileUpdateResult(ProfileLock Lock, IReadOnlyList<ProfileWarning> Warnings);

/// <summary>
/// Écriture des profils HRP et RP, partagée entre le hub (le joueur en jeu) et la façade Ashfall Connect
/// (le portail web) : même verrouillage, même validation des images, mêmes notifications SignalR.
/// Contrat par champ du <see cref="UserProfileDto"/> : null = inchangé ; pour la photo HRP, la bannière et
/// le style de carte, chaîne vide = retirer.
/// </summary>
public sealed class ProfileService
{
    // ~2 Mo décodés : la bannière part dans chaque fiche récupérée par les autres joueurs.
    public const int MaxRpBannerBase64Length = 2_800_000;
    public const int MaxRpBannerDimension = 4096;

    // ~1 Mo décodé : le client recadre les photos de profil en 512 × 512, la marge couvre les arrondis d'encodage.
    public const int MaxProfilePictureBase64Length = 1_400_000;
    public const int MaxProfilePictureDimension = 1024;

    // Même plafond que le client (ProfileCardStyle.MaxJsonLength) : quelques couleurs et réglages, jamais plus.
    public const int MaxRpCardStyleLength = 1024;

    // Longueurs de l'éditeur du plugin (EditProfileUi). Appliquées ici, et pas seulement dans l'interface,
    // parce qu'un client modifié peut appeler UserSetProfile avec n'importe quelle taille : chaque fiche est
    // ensuite renvoyée à tous les joueurs qui la consultent.
    public const int MaxRpNameLength = 30;
    public const int MaxRpShortLength = 50;
    public const int MaxRpLongLength = 100;
    public const int MaxRpAdditionalInfoLength = 3000;
    public const int MaxRpDescriptionLength = 3000;
    public const int MaxRpNameColorLength = 16;
    public const int MaxHrpDescriptionLength = 1000;
    public const int MaxMoodlesDataLength = 100_000;
    public const int MaxCustomFieldNameLength = 30;
    public const int MaxCustomFieldValueLength = 200;
    public const int MaxCustomFieldSectionLength = 30;
    public const int MaxCustomFieldsPerSection = 10;
    public const int MaxNamedCustomFieldSections = 6;

    private readonly IDbContextFactory<MareDbContext> _dbFactory;
    private readonly IHubContext<Hubs.MareHub, IMareHub> _hub;
    private readonly IRedisDatabase _redis;
    private readonly ILogger<ProfileService> _logger;

    public ProfileService(IDbContextFactory<MareDbContext> dbFactory, IHubContext<Hubs.MareHub, IMareHub> hub,
        IRedisDatabase redis, ILogger<ProfileService> logger)
    {
        _dbFactory = dbFactory;
        _hub = hub;
        _redis = redis;
        _logger = logger;
    }

    // Ces fonctions renvoient l'image à enregistrer, sans ses métadonnées, ou null si elle est refusée.
    public static string? SanitizeRpBanner(string base64)
        => ProfileImageSanitizer.Sanitize(base64, MaxRpBannerBase64Length, MaxRpBannerDimension);

    public static string? SanitizeProfilePicture(string base64)
        => ProfileImageSanitizer.Sanitize(base64, MaxProfilePictureBase64Length, MaxProfilePictureDimension);

    public static bool IsValidRpCardStyle(string json)
    {
        if (json.Length > MaxRpCardStyleLength) return false;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static ProfileLock LockOf(UserProfileData? hrp)
        => hrp?.ProfileDisabled == true ? ProfileLock.Disabled
            : hrp?.FlaggedForReport == true ? ProfileLock.Flagged
            : ProfileLock.None;

    public async Task<ProfileLock> GetLockAsync(string uid, CancellationToken ct = default)
    {
        using var db = _dbFactory.CreateDbContext();
        var hrp = await db.UserProfileData.AsNoTracking().SingleOrDefaultAsync(u => u.UserUID == uid, ct).ConfigureAwait(false);
        return LockOf(hrp);
    }

    /// Applique <paramref name="dto"/> au profil de dto.User.UID. Un profil signalé ou désactivé n'est pas
    /// modifié (Lock != None). Une image refusée laisse l'actuelle en place et produit un avertissement.
    public async Task<ProfileUpdateResult> UpdateAsync(UserProfileDto dto, CancellationToken ct = default)
    {
        dto = BoundTextFields(dto);
        var uid = dto.User.UID;
        var warnings = new List<ProfileWarning>();

        using (var db = _dbFactory.CreateDbContext())
        {
            var existingHrpData = await db.UserProfileData.SingleOrDefaultAsync(u => u.UserUID == uid, ct).ConfigureAwait(false);
            var profileLock = LockOf(existingHrpData);
            if (profileLock != ProfileLock.None) return new ProfileUpdateResult(profileLock, warnings);

            // --- Profil HRP ---
            // Le client renvoie la photo déjà en place à chaque sauvegarde : seule une photo qui change est validée, puis
            // enregistrée sans ses métadonnées, pour ne pas refuser à chaque enregistrement une image publiée avant la validation.
            var newHrpPicture = dto.ProfilePictureBase64;
            if (!string.IsNullOrEmpty(newHrpPicture)
                && !string.Equals(newHrpPicture, existingHrpData?.Base64ProfileImage, StringComparison.Ordinal))
            {
                newHrpPicture = SanitizeProfilePicture(newHrpPicture);
                if (newHrpPicture == null) warnings.Add(ProfileWarning.HrpPictureRejected);
            }

            if (existingHrpData != null)
            {
                if (string.Equals("", newHrpPicture, StringComparison.OrdinalIgnoreCase))
                {
                    existingHrpData.Base64ProfileImage = null;
                }
                else if (newHrpPicture != null)
                {
                    existingHrpData.Base64ProfileImage = newHrpPicture;
                }

                if (dto.IsNSFW != null) existingHrpData.IsNSFW = dto.IsNSFW.Value;
                if (dto.Description != null) existingHrpData.UserDescription = dto.Description;
            }
            else
            {
                await db.UserProfileData.AddAsync(new UserProfileData
                {
                    UserUID = uid,
                    Base64ProfileImage = string.IsNullOrEmpty(newHrpPicture) ? null : newHrpPicture,
                    UserDescription = dto.Description,
                    IsNSFW = dto.IsNSFW ?? false,
                }, ct).ConfigureAwait(false);
            }

            // --- Profil RP (par personnage) ---
            if (!string.IsNullOrEmpty(dto.CharacterName) && dto.WorldId.HasValue)
            {
                // null = ne pas toucher, chaîne vide = retirer la bannière, sinon image validée.
                var bannerChanged = false;
                string? newBanner = null;
                if (dto.RpBannerBase64 != null)
                {
                    if (dto.RpBannerBase64.Length == 0)
                    {
                        bannerChanged = true;
                    }
                    else if (SanitizeRpBanner(dto.RpBannerBase64) is { } banner)
                    {
                        bannerChanged = true;
                        newBanner = banner;
                    }
                    else
                    {
                        warnings.Add(ProfileWarning.RpBannerRejected);
                    }
                }

                // Même contrat pour le style de la carte : null = ne pas toucher, chaîne vide = style par défaut.
                var cardStyleChanged = false;
                string? newCardStyle = null;
                if (dto.RpCardStyle != null)
                {
                    if (dto.RpCardStyle.Length == 0)
                    {
                        cardStyleChanged = true;
                    }
                    else if (IsValidRpCardStyle(dto.RpCardStyle))
                    {
                        cardStyleChanged = true;
                        newCardStyle = dto.RpCardStyle;
                    }
                    else
                    {
                        warnings.Add(ProfileWarning.RpCardStyleRejected);
                    }
                }

                var existingRpData = await db.CharacterRpProfiles
                    .SingleOrDefaultAsync(u => u.UserUID == uid && u.CharacterName == dto.CharacterName && u.WorldId == dto.WorldId, ct)
                    .ConfigureAwait(false);

                // Même règle que la photo HRP : seule une photo qui change est validée.
                var newRpPicture = dto.RpProfilePictureBase64;
                if (!string.IsNullOrEmpty(newRpPicture)
                    && !string.Equals(newRpPicture, existingRpData?.RpProfilePictureBase64, StringComparison.Ordinal))
                {
                    newRpPicture = SanitizeProfilePicture(newRpPicture);
                    if (newRpPicture == null) warnings.Add(ProfileWarning.RpPictureRejected);
                }

                if (existingRpData != null)
                {
                    if (dto.RpDescription != null) existingRpData.RpDescription = dto.RpDescription;
                    if (newRpPicture != null) existingRpData.RpProfilePictureBase64 = newRpPicture.Length == 0 ? null : newRpPicture;
                    if (bannerChanged) existingRpData.RpBannerBase64 = newBanner;
                    if (cardStyleChanged) existingRpData.RpCardStyle = newCardStyle;
                    if (dto.IsRpNSFW != null) existingRpData.IsRpNSFW = dto.IsRpNSFW.Value;
                    if (dto.RpFirstName != null) existingRpData.RpFirstName = dto.RpFirstName;
                    if (dto.RpLastName != null) existingRpData.RpLastName = dto.RpLastName;
                    if (dto.RpTitle != null) existingRpData.RpTitle = dto.RpTitle;
                    if (dto.RpAge != null) existingRpData.RpAge = dto.RpAge;
                    if (dto.RpRace != null) existingRpData.RpRace = dto.RpRace;
                    if (dto.RpEthnicity != null) existingRpData.RpEthnicity = dto.RpEthnicity;
                    if (dto.RpHeight != null) existingRpData.RpHeight = dto.RpHeight;
                    if (dto.RpBuild != null) existingRpData.RpBuild = dto.RpBuild;
                    if (dto.RpResidence != null) existingRpData.RpResidence = dto.RpResidence;
                    if (dto.RpOccupation != null) existingRpData.RpOccupation = dto.RpOccupation;
                    if (dto.RpAffiliation != null) existingRpData.RpAffiliation = dto.RpAffiliation;
                    if (dto.RpAlignment != null) existingRpData.RpAlignment = dto.RpAlignment;
                    if (dto.RpAdditionalInfo != null) existingRpData.RpAdditionalInfo = dto.RpAdditionalInfo;
                    if (dto.RpNameColor != null) existingRpData.RpNameColor = dto.RpNameColor;
                    if (dto.RpCustomFields != null) existingRpData.RpCustomFields = dto.RpCustomFields;
                    if (dto.MoodlesData != null) existingRpData.MoodlesData = dto.MoodlesData;
                    if (dto.ChatIcon.HasValue) existingRpData.ChatIcon = dto.ChatIcon.Value;
                    if (dto.RpLevel.HasValue) existingRpData.RpLevel = dto.RpLevel.Value;
                    if (dto.RpVisibility is { } visibility && Enum.IsDefined(visibility)) existingRpData.Visibility = visibility;
                }
                else
                {
                    await db.CharacterRpProfiles.AddAsync(new CharacterRpProfileData
                    {
                        UserUID = uid,
                        CharacterName = dto.CharacterName,
                        WorldId = dto.WorldId.Value,
                        RpProfilePictureBase64 = string.IsNullOrEmpty(newRpPicture) ? null : newRpPicture,
                        RpBannerBase64 = newBanner,
                        RpCardStyle = newCardStyle,
                        RpDescription = dto.RpDescription,
                        IsRpNSFW = dto.IsRpNSFW ?? false,
                        RpFirstName = dto.RpFirstName,
                        RpLastName = dto.RpLastName,
                        RpTitle = dto.RpTitle,
                        RpAge = dto.RpAge,
                        RpRace = dto.RpRace,
                        RpEthnicity = dto.RpEthnicity,
                        RpHeight = dto.RpHeight,
                        RpBuild = dto.RpBuild,
                        RpResidence = dto.RpResidence,
                        RpOccupation = dto.RpOccupation,
                        RpAffiliation = dto.RpAffiliation,
                        RpAlignment = dto.RpAlignment,
                        RpAdditionalInfo = dto.RpAdditionalInfo,
                        RpNameColor = dto.RpNameColor,
                        RpCustomFields = dto.RpCustomFields,
                        MoodlesData = dto.MoodlesData,
                        ChatIcon = dto.ChatIcon ?? 0,
                        RpLevel = dto.RpLevel ?? 0,
                        Visibility = dto.RpVisibility is { } newVisibility && Enum.IsDefined(newVisibility) ? newVisibility : RpProfileVisibility.PairsAndSyncshell,
                    }, ct).ConfigureAwait(false);
                }
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        await NotifyAsync(uid, new UserDto(dto.User)).ConfigureAwait(false);
        return new ProfileUpdateResult(ProfileLock.None, warnings);
    }

    /// Supprime la fiche RP d'un personnage. Renvoie false si elle n'existait pas.
    public async Task<bool> DeleteRpProfileAsync(UserData user, string characterName, uint worldId, CancellationToken ct = default)
    {
        using (var db = _dbFactory.CreateDbContext())
        {
            var rpData = await db.CharacterRpProfiles
                .SingleOrDefaultAsync(u => u.UserUID == user.UID && u.CharacterName == characterName && u.WorldId == worldId, ct)
                .ConfigureAwait(false);
            if (rpData == null) return false;

            // Sans ce retrait, le repli « aucun gérant désigné » afficherait l'établissement sur les autres fiches du compte.
            var managedEstablishments = await db.Establishments
                .Where(e => e.ManagerRpProfileId == rpData.Id)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            foreach (var establishment in managedEstablishments) establishment.ShowManagerOnProfile = false;

            db.CharacterRpProfiles.Remove(rpData);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        // Le monde seul, sans le nom : une paire ne doit pas découvrir un personnage masqué par cette notification.
        await NotifyAsync(user.UID, new UserDto(user, null, worldId)).ConfigureAwait(false);
        return true;
    }

    /// Paires non en pause et connectées, plus le joueur lui-même. L'écriture est déjà validée :
    /// un échec de notification ne doit pas être annoncé comme un échec d'enregistrement.
    private async Task NotifyAsync(string uid, UserDto notification)
    {
        try
        {
            List<string> unpaused;
            using (var db = _dbFactory.CreateDbContext())
            {
                var entries = await PairQueries.GetAllPairedClientsWithPauseStateAsync(db, uid).ConfigureAwait(false);
                unpaused = entries.Where(e => !e.IsPaused).Select(e => e.UID).ToList();
            }

            if (unpaused.Count > 0)
            {
                var idents = await _redis.GetAllAsync<string>(unpaused.Select(u => "UID:" + u).ToHashSet(StringComparer.Ordinal)).ConfigureAwait(false);
                var online = unpaused.Where(u => idents.TryGetValue("UID:" + u, out var ident) && !string.IsNullOrEmpty(ident)).ToList();
                if (online.Count > 0) await _hub.Clients.Users(online).Client_UserUpdateProfile(notification).ConfigureAwait(false);
            }

            await _hub.Clients.User(uid).Client_UserUpdateProfile(notification).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Notification de mise à jour de profil échouée");
        }
    }

    /// Tronque chaque texte à la longueur de l'éditeur du plugin. null reste null (« inchangé »).
    public static UserProfileDto BoundTextFields(UserProfileDto dto) => dto with
    {
        Description = Bound(dto.Description, MaxHrpDescriptionLength),
        RpDescription = Bound(dto.RpDescription, MaxRpDescriptionLength),
        RpFirstName = Bound(dto.RpFirstName, MaxRpNameLength),
        RpLastName = Bound(dto.RpLastName, MaxRpNameLength),
        RpTitle = Bound(dto.RpTitle, MaxRpLongLength),
        RpAge = Bound(dto.RpAge, MaxRpShortLength),
        RpRace = Bound(dto.RpRace, MaxRpShortLength),
        RpEthnicity = Bound(dto.RpEthnicity, MaxRpShortLength),
        RpHeight = Bound(dto.RpHeight, MaxRpShortLength),
        RpBuild = Bound(dto.RpBuild, MaxRpLongLength),
        RpResidence = Bound(dto.RpResidence, MaxRpLongLength),
        RpOccupation = Bound(dto.RpOccupation, MaxRpLongLength),
        RpAffiliation = Bound(dto.RpAffiliation, MaxRpLongLength),
        RpAlignment = Bound(dto.RpAlignment, MaxRpLongLength),
        RpAdditionalInfo = Bound(dto.RpAdditionalInfo, MaxRpAdditionalInfoLength),
        RpNameColor = Bound(dto.RpNameColor, MaxRpNameColorLength),
        // Au-delà, ce n'est plus une liste de statuts : on ignore l'envoi plutôt que de stocker un JSON tronqué.
        MoodlesData = dto.MoodlesData is { Length: > MaxMoodlesDataLength } ? null : dto.MoodlesData,
        RpCustomFields = dto.RpCustomFields == null ? null : BoundCustomFields(dto.RpCustomFields),
    };

    private static string? Bound(string? value, int max)
        => value is null || value.Length <= max ? value : value[..max];

    /// Mêmes règles que l'éditeur du plugin (RpCustomFieldGroups) : 10 champs par catégorie, 6 catégories
    /// nommées en plus de « Détails du personnage » (catégorie vide). L'ordre envoyé par le client est conservé.
    public static string BoundCustomFields(string raw)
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
                var name = Bound(Str(el, "Name") ?? Str(el, "name"), MaxCustomFieldNameLength) ?? string.Empty;
                var value = Bound(Str(el, "Value") ?? Str(el, "value"), MaxCustomFieldValueLength) ?? string.Empty;
                var section = Bound(Str(el, "Section") ?? Str(el, "section"), MaxCustomFieldSectionLength) ?? string.Empty;

                perSection.TryGetValue(section, out var count);
                if (count == 0 && section.Length > 0 && perSection.Keys.Count(k => k.Length > 0) >= MaxNamedCustomFieldSections) continue;
                if (count >= MaxCustomFieldsPerSection) continue;
                perSection[section] = count + 1;

                var order = (el.TryGetProperty("Order", out var o) || el.TryGetProperty("order", out o))
                            && o.ValueKind == JsonValueKind.Number && o.TryGetInt32(out var n) ? n : items.Count;
                items.Add(new RpCustomField { Name = name, Value = value, Order = order, Section = section });
            }
            return JsonSerializer.Serialize(items);
        }
        catch (JsonException)
        {
            return "[]";
        }

        static string? Str(JsonElement el, string key)
            => el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
