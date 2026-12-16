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
