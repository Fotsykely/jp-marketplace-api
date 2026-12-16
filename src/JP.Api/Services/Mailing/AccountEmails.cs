namespace JP.Api.Services.Mailing;

/// <summary>
/// The mails about an account (password, address), in French and with "tu" like the site.
/// The lifespans are the single source of truth: Program.cs configures Identity with them and the mails quote them.
/// </summary>
public static class AccountEmails
{
    public static readonly TimeSpan PasswordResetLifespan = TimeSpan.FromHours(1);
    public static readonly TimeSpan EmailConfirmationLifespan = TimeSpan.FromDays(3);

    /// <summary>Nobody gets two mails of the same kind for their account within this delay (anti-spam).</summary>
    public static readonly TimeSpan ResendDelay = TimeSpan.FromMinutes(2);

    public static EmailContent Welcome(string userName, string confirmLink) =>
        EmailRenderer.Render(new EmailTemplate(
            "Bienvenue sur JP Marketplace",
            "Bienvenue !",
            [
                $"Bonjour {userName},",
                "Ton compte est créé : tu peux déjà parcourir les annonces. Pour publier un article, faire une offre ou réserver, confirme d'abord que cette adresse e-mail est bien la tienne.",
                $"Le lien est valable {Duration(EmailConfirmationLifespan)}."
            ],
            new EmailAction("Confirmer mon adresse", confirmLink),
            "Tu n'as pas créé de compte ? Ignore ce message : sans confirmation, il ne se passera rien."));

    /// <summary>The welcome mail of an account created with Google: the address is already confirmed, so no link to confirm.</summary>
    public static EmailContent WelcomeConfirmed(string userName, string homeLink) =>
        EmailRenderer.Render(new EmailTemplate(
            "Bienvenue sur JP Marketplace",
            "Bienvenue !",
            [
                $"Bonjour {userName},",
                "Ton compte est créé avec ton compte Google, et ton adresse e-mail est déjà confirmée : tu peux publier, faire des offres et réserver.",
                "Tu n'as pas de mot de passe sur JP Marketplace. Si tu veux en choisir un, utilise « Mot de passe oublié ? » sur la page de connexion."
            ],
            new EmailAction("Parcourir les annonces", homeLink),
            "Tu n'as pas créé de compte ? Réponds-nous : on fermera ce compte."));

    public static EmailContent ConfirmEmail(string userName, string confirmLink) =>
        EmailRenderer.Render(new EmailTemplate(
            "Confirme ton adresse e-mail",
            "Confirme ton adresse",
            [
                $"Bonjour {userName},",
                $"Clique sur le bouton ci-dessous pour confirmer ton adresse e-mail. Le lien est valable {Duration(EmailConfirmationLifespan)}."
            ],
            new EmailAction("Confirmer mon adresse", confirmLink),
            "Tu n'as rien demandé ? Ignore ce message."));

    public static EmailContent PasswordReset(string userName, string link) =>
        EmailRenderer.Render(new EmailTemplate(
            "Réinitialise ton mot de passe",
            "Mot de passe oublié ?",
            [
                $"Bonjour {userName},",
                $"Tu as demandé à choisir un nouveau mot de passe. Clique sur le bouton ci-dessous : le lien est valable {Duration(PasswordResetLifespan)} et ne fonctionne qu'une seule fois."
            ],
            new EmailAction("Choisir un nouveau mot de passe", link),
            "Tu n'as rien demandé ? Ignore ce message : ton mot de passe actuel reste valable."));

    public static EmailContent PasswordChanged(string userName, string forgotPasswordLink) =>
        EmailRenderer.Render(new EmailTemplate(
            "Ton mot de passe a été modifié",
            "Mot de passe modifié",
            [
                $"Bonjour {userName},",
                "Le mot de passe de ton compte vient d'être modifié, et tu as été déconnecté de tous tes appareils."
            ],
            new EmailAction("Ce n'était pas moi", forgotPasswordLink),
            "Si c'est bien toi, tu n'as rien à faire. Sinon, clique sur le bouton pour reprendre la main sur ton compte."));

    // "1 heure", "3 jours": what a person reads, from the same value Identity uses
    private static string Duration(TimeSpan value) => value.TotalHours < 24
        ? $"{(int)value.TotalHours} heure{((int)value.TotalHours > 1 ? "s" : "")}"
        : $"{(int)value.TotalDays} jour{((int)value.TotalDays > 1 ? "s" : "")}";
}
