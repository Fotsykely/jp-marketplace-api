namespace JP.Api.Services.Mailing;

/// <summary>
/// The mails about an offer or a reservation, in French and with "tu" like the site. Each one goes to the person who
/// did NOT act, so it says what happened and what they can do next. Pure text: <see cref="NotificationService"/>
/// finds who to tell and what the values are.
/// </summary>
public static class NegotiationEmails
{
    // The layout already ends with "you get this mail because an account uses this address": this one says what the mail is for
    private const string Reason = "Ces messages te préviennent quand une annonce, une offre ou une réservation de ton compte change.";

    public static EmailContent OfferReceived(string seller, string buyer, string title, string amount, string price, string link) =>
        Render($"Nouvelle offre de {amount} sur « {title} »", "Nouvelle offre",
            [
                $"Bonjour {seller},",
                $"{buyer} te propose {amount} pour « {title} » (prix affiché : {price}).",
                "Tu peux accepter, refuser, ou répondre avec un autre prix."
            ],
            "Voir l'offre", link);

    public static EmailContent CounterOfferToBuyer(string buyer, string seller, string title, string amount, string link) =>
        Render($"{seller} te propose {amount} pour « {title} »", "Contre-offre",
            [
                $"Bonjour {buyer},",
                $"{seller} te répond avec un autre prix : {amount} pour « {title} ».",
                "Tu peux accepter, refuser, ou proposer un autre montant."
            ],
            "Répondre", link);

    public static EmailContent CounterOfferToSeller(string seller, string buyer, string title, string amount, string link) =>
        Render($"{buyer} te propose {amount} pour « {title} »", "Nouveau prix proposé",
            [
                $"Bonjour {seller},",
                $"{buyer} te répond avec un autre prix : {amount} pour « {title} ».",
                "Tu peux accepter, refuser, ou proposer un autre montant."
            ],
            "Répondre", link);

    public static EmailContent OfferAcceptedToBuyer(string buyer, string seller, string title, string amount, TimeSpan holdFor, string link) =>
        Render($"Ton offre de {amount} sur « {title} » est acceptée", "Offre acceptée",
            [
                $"Bonjour {buyer},",
                $"{seller} a accepté ton offre de {amount} : « {title} » est réservé pour toi.",
                "Le paiement se fait en main propre. Le numéro de téléphone de la personne est sur la page « Mes offres », dans l'onglet des réservations.",
                $"Si la vente n'est pas conclue dans les {Duration(holdFor)}, la réservation prend fin et l'article revient en vente."
            ],
            "Voir ma réservation", link);

    public static EmailContent CounterAcceptedToSeller(string seller, string buyer, string title, string amount, TimeSpan holdFor, string link) =>
        Render($"{buyer} a accepté ta contre-offre de {amount}", "Contre-offre acceptée",
            [
                $"Bonjour {seller},",
                $"{buyer} a accepté ton prix de {amount} : « {title} » est réservé pour cette personne.",
                "Le paiement se fait en main propre. Son numéro de téléphone est sur la page « Mes ventes », dans l'onglet des réservations.",
                $"Si la vente n'est pas conclue dans les {Duration(holdFor)}, la réservation prend fin et l'article revient en vente."
            ],
            "Voir la réservation", link);

    public static EmailContent ReservedAtAskingPrice(string seller, string buyer, string title, string price, TimeSpan holdFor, string link) =>
        Render($"« {title} » est réservé par {buyer}", "Article réservé",
            [
                $"Bonjour {seller},",
                $"{buyer} a réservé « {title} » au prix affiché : {price}.",
                "Le paiement se fait en main propre. Son numéro de téléphone est sur la page « Mes ventes », dans l'onglet des réservations.",
                $"Si la vente n'est pas conclue dans les {Duration(holdFor)}, la réservation prend fin et l'article revient en vente."
            ],
            "Voir la réservation", link);

    public static EmailContent OfferDeclinedToBuyer(string buyer, string seller, string title, string amount, string link) =>
        Render($"Ton offre sur « {title} » n'a pas été acceptée", "Offre refusée",
            [
                $"Bonjour {buyer},",
                $"{seller} a refusé ton offre de {amount} pour « {title} ».",
                "Tu peux proposer un autre prix, ou réserver l'article au prix affiché s'il est toujours disponible."
            ],
            "Voir l'article", link);

    public static EmailContent CounterDeclinedToSeller(string seller, string buyer, string title, string amount, string link) =>
        Render($"{buyer} a refusé ta contre-offre sur « {title} »", "Contre-offre refusée",
            [
                $"Bonjour {seller},",
                $"{buyer} a refusé ton prix de {amount} pour « {title} ».",
                "L'article reste en vente : d'autres offres peuvent encore arriver."
            ],
            "Voir mes ventes", link);

    public static EmailContent OfferClosedBecauseReserved(string buyer, string title, string amount, string link) =>
        Render($"« {title} » n'est plus disponible", "Offre close",
            [
                $"Bonjour {buyer},",
                $"Ton offre de {amount} sur « {title} » n'a pas abouti : l'article vient d'être réservé par quelqu'un d'autre.",
                "Si cette réservation est annulée ou n'aboutit pas, l'article reviendra en vente."
            ],
            "Voir l'article", link);

    public static EmailContent OfferClosedBecauseSold(string buyer, string title, string amount, string link) =>
        Render($"« {title} » a été vendu", "Offre close",
            [
                $"Bonjour {buyer},",
                $"Ton offre de {amount} sur « {title} » n'a pas abouti : l'article a été vendu.",
                "Il y a sûrement d'autres articles qui te plairont."
            ],
            "Parcourir le catalogue", link);

    public static EmailContent ReservationCancelledToBuyer(string buyer, string seller, string title, string link) =>
        Render($"La réservation de « {title} » a été annulée", "Réservation annulée",
            [
                $"Bonjour {buyer},",
                $"{seller} a annulé ta réservation de « {title} » : l'article est de nouveau en vente."
            ],
            "Voir l'article", link);

    public static EmailContent ReservationCancelledToSeller(string seller, string buyer, string title, string link) =>
        Render($"{buyer} a annulé sa réservation de « {title} »", "Réservation annulée",
            [
                $"Bonjour {seller},",
                $"{buyer} a annulé sa réservation de « {title} » : l'article est de nouveau en vente."
            ],
            "Voir mes ventes", link);

    public static EmailContent ReservationExpiredToSeller(string seller, string buyer, string title, TimeSpan heldFor, string link) =>
        Render($"La réservation de « {title} » a expiré", "Réservation expirée",
            [
                $"Bonjour {seller},",
                $"La réservation de « {title} » par {buyer} a pris fin sans vente au bout de {Duration(heldFor)} : l'article est de nouveau en vente."
            ],
            "Voir mes ventes", link);

    public static EmailContent ReservationExpiredToBuyer(string buyer, string title, TimeSpan heldFor, string link) =>
        Render($"Ta réservation de « {title} » a expiré", "Réservation expirée",
            [
                $"Bonjour {buyer},",
                $"Ta réservation de « {title} » a pris fin au bout de {Duration(heldFor)} : l'article est de nouveau en vente.",
                "Tu peux le réserver à nouveau s'il est toujours disponible."
            ],
            "Voir l'article", link);

    public static EmailContent ItemSold(string buyer, string seller, string title, string link) =>
        Render($"Vente conclue : « {title} »", "Vente conclue",
            [
                $"Bonjour {buyer},",
                $"{seller} a marqué « {title} » comme vendu : la vente est conclue. Merci d'avoir utilisé JP Marketplace !"
            ],
            "Voir mes achats", link);

    private static EmailContent Render(string subject, string heading, IReadOnlyList<string> paragraphs, string actionLabel, string link) =>
        EmailRenderer.Render(new EmailTemplate(subject, heading, paragraphs, new EmailAction(actionLabel, link), Reason));

    // "48 heures", "2 jours": what a person reads, from the same value the expiry worker uses
    private static string Duration(TimeSpan value)
    {
        if (value.TotalHours > 72) return $"{(int)Math.Round(value.TotalDays)} jours";
        var hours = (int)Math.Max(1, Math.Round(value.TotalHours));
        return $"{hours} heure{(hours > 1 ? "s" : "")}";
    }
}
