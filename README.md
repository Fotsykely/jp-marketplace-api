# JP — Peer-to-Peer Marketplace API

A REST API for a peer-to-peer marketplace (think Vinted) where individuals buy and sell items, mostly pre-owned but new ones too, built with **ASP.NET Core 10**, **Entity Framework Core** and **PostgreSQL**.

## Tech stack

| Layer | Technology |
|---|---|
| Runtime / framework | .NET 10, ASP.NET Core Web API (controllers) |
| Data access | Entity Framework Core 10 + Npgsql |
| Database | PostgreSQL 17 |
| Authentication | ASP.NET Core Identity + JWT (7 days, revocable), sign-in with Google (`Google.Apis.Auth`) |
| E-mail | [MailKit](https://github.com/jstedfast/MailKit) over SMTP, sent from an outbox table by a background worker; [Mailpit](https://mailpit.axllent.org) in development, [Resend](https://resend.com) for real delivery |
| API docs | OpenAPI + [Scalar](https://scalar.com) UI |
| Tooling | `dotnet-ef` (local tool), Docker Compose (optional) |

## Getting started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- PostgreSQL 17 — either via Docker **or** installed locally

### 1. Start PostgreSQL

**Option A — Docker**

```bash
docker compose up -d
```

This starts PostgreSQL **and Mailpit** (the fake SMTP server that catches the e-mails of development, see step 3).

**Option B — Local install (macOS / Homebrew)**

```bash
brew install postgresql@17
brew services start postgresql@17
export PATH="/opt/homebrew/opt/postgresql@17/bin:$PATH"

psql postgres -c "CREATE USER jp_marketplace WITH PASSWORD 'jp_marketplace' CREATEDB;"
createdb -O jp_marketplace jp_marketplace
```

The default connection string lives in `src/JP.Api/appsettings.Development.json`:

```
Host=localhost;Port=5432;Database=jp_marketplace;Username=jp_marketplace;Password=jp_marketplace
```

These are local development credentials only. Real secrets (JWT key, payment keys, SMTP password, Google client id) go through `dotnet user-secrets`, never in the repository.

With the local install, start Mailpit alone with `docker compose up -d mailpit`.

### 2. Configure Stripe (test mode, optional)

Online payment is **off by default** (`Payments:Enabled` is `false` in `appsettings.json`): the buyer pays the seller in person at handover, and the seller closes the sale with `mark-sold`. Skip this section unless you turn it on (`dotnet user-secrets set "Payments:Enabled" "true"`).

Create a free [Stripe](https://dashboard.stripe.com/register) account, stay in **test mode**, and install the [Stripe CLI](https://docs.stripe.com/stripe-cli). The keys go through `dotnet user-secrets` (stored outside the repository):

```bash
cd src/JP.Api
dotnet user-secrets set "Stripe:SecretKey" "sk_test_..."      # Dashboard > Developers > API keys

# In another terminal: forwards Stripe events to the API and prints the webhook secret (whsec_...)
stripe listen --forward-to localhost:5088/api/stripe/webhook
dotnet user-secrets set "Stripe:WebhookSecret" "whsec_..."
```

The currency is the `Stripe:Currency` setting in `appsettings.json` (`eur` by default, `mga` also works: it has no minor unit and is handled). Test card: `4242 4242 4242 4242`, any future date, any CVC.

### 3. E-mails

The API sends e-mails (welcome, confirm the address, forgot password, and a notification for every offer and reservation event). It never sends from inside a request: it writes the mail to the `OutboxEmails` table, in the same transaction as the change it reports, and a background worker delivers it over SMTP, retrying with a growing delay when the server is down.

**In development nothing to do**: `appsettings.Development.json` points to Mailpit (`localhost:1025`, no login). Read the mails at <http://localhost:8025>. Nothing leaves your machine, so the demo users (`@jp-marketplace.dev`) are safe.

**To really send** (to yourself, while there is no domain name), use [Resend](https://resend.com) over SMTP. Create an API key with the **"Sending access"** permission only, then:

```bash
cd src/JP.Api
dotnet user-secrets set "Email:Smtp:Host" "smtp.resend.com"
dotnet user-secrets set "Email:Smtp:Port" "587"
dotnet user-secrets set "Email:Smtp:Security" "StartTls"     # None | StartTls | SslOnConnect
dotnet user-secrets set "Email:Smtp:UserName" "resend"
dotnet user-secrets set "Email:Smtp:Password" "re_..."       # the API key
dotnet user-secrets set "Email:FromAddress" "onboarding@resend.dev"
```

Without a domain name Resend only accepts the sender `onboarding@resend.dev`, and only delivers to the address of **your own Resend account**: the mail of anybody else is refused (the outbox keeps it and retries, then gives up after `EmailOutbox:MaxAttempts`). Once the site has a domain, verify it in Resend (the SPF and DKIM DNS records) and set `Email:FromAddress` to `no-reply@<domain>`: nothing else changes. The free plan allows about 100 mails a day, which the notifications can reach on a busy day.

Gmail works too, for testers before a domain exists: `smtp.gmail.com`, port `587`, `StartTls`, your address as user name and an [app password](https://myaccount.google.com/apppasswords) as password (about 500 recipients a day).

The API **refuses to log in over an unencrypted connection** (`Security: None` with a user name) so a wrong setting can never put the API key on the network in clear text. With no `Email:Smtp:Host` the mails simply wait in the outbox.

`Frontend:BaseUrl` (`http://localhost:3000`) is the site the links in the mails point to. Set it to the public address in production.

| Setting | Default | |
|---|---|---|
| `EmailOutbox:PollInterval` | `00:00:05` | How often the worker looks for mails to send |
| `EmailOutbox:BatchSize` | `20` | Mails taken per cycle |
| `EmailOutbox:MaxAttempts` | `5` | A mail that fails this many times is abandoned |
| `EmailOutbox:RetryBaseDelay` | `00:01:00` | Wait after the first failure, doubled each time (1 h at most) |
| `EmailOutbox:Retention` | `30.00:00:00` | How long a sent or abandoned mail stays as a journal (its body is erased once sent) |

### 4. Sign in with Google (optional)

Without it the endpoint answers `404` and the front end hides the button. In the [Google Cloud Console](https://console.cloud.google.com/apis/credentials): configure the OAuth consent screen, then create an **OAuth client ID** of type **Web application** with the authorized redirect URI `http://localhost:3000/connexion/google/callback` (the front end's address, not this API's). Then:

```bash
cd src/JP.Api
dotnet user-secrets set "Google:ClientId" "<id>.apps.googleusercontent.com"
```

The client **secret** is not given to this API: only the front end needs it (`GOOGLE_CLIENT_SECRET`, see its README). The API receives the ID token and checks it itself: signature, issuer, expiry and that it was issued for this client id.

### 5. Run the API

```bash
dotnet run --project src/JP.Api --launch-profile http
```

In the Development environment the app applies the EF Core migrations and inserts demo data (categories, two users with one shop each, three items) on startup.

- Interactive API docs: <http://localhost:5088/scalar>
- OpenAPI spec: <http://localhost:5088/openapi/v1.json>

## API

| Method | Endpoint | Description |
|---|---|---|
| `POST` | `/api/auth/register` | Create an account, returns a JWT (7 days). Queues the welcome mail, which carries the link to confirm the address |
| `POST` | `/api/auth/login` | Log in with user name or email, returns a JWT. Works with an unconfirmed address. `401` for a wrong password **and** for a locked account (same answer, see "Request limits") |
| `POST` | `/api/auth/google` | `{ idToken, userName?, city? }`. Sign in with a Google ID token. `404` until `Google:ClientId` is set; `401` for a forged token or an address Google has not verified; `200` known person; `201` new account; `409` `code: username_required` with a `suggestedUserName` when a new person has not chosen a user name yet; `400` on a taken or invalid `userName` |
| `POST` | `/api/auth/forgot-password` | `{ email }`. Always `204`, whether the account exists or not. Queues a link valid for 1 hour (at most one mail every 2 minutes per account) |
| `POST` | `/api/auth/reset-password` | `{ userId, token, newPassword }`. `204`; `400` for an invalid or expired link, or (on `newPassword`) a weak password. The link works once, confirms the address, and **ends every open session** |
| `POST` | `/api/auth/confirm-email` | `{ userId, token }`. `204`, idempotent; `400` for an invalid or expired link (valid 3 days). Does not log anyone in and does not end sessions |
| `POST` | `/api/auth/resend-confirmation` | 🔒 `204`; `429` with `Retry-After: 120` when a mail was queued less than 2 minutes ago |
| `POST` | `/api/auth/logout-all` | 🔒 "Log out of every device": `204`. Every token issued before is refused from now on |
| `GET` | `/api/auth/me` | 🔒 Current account, with my phone number, whether it is on WhatsApp, and whether my e-mail address is confirmed |
| `PUT` | `/api/users/me/contact` | 🔒 `{ "phoneNumber": "034 12 345 67", "isWhatsApp": true }`. Private; cannot be removed. `400` on an invalid number |
| `GET` | `/api/users/{id}` | Public seller profile (no email) with the list of their active shops |
| `GET` | `/api/categories` | List categories (two-level hierarchy) |
| `GET` | `/api/items` | Search the catalogue (filters, sorting, pagination) |
| `GET` | `/api/items/{id}` | Item details |
| `POST` | `/api/items` | 🔒 Create a listing from one of your shops (`shopId` required; `403` if the shop is not yours, `409` if it is paused or `email_not_confirmed`) |
| `PUT` | `/api/items/{id}` | 🔒 Update a listing (owner only, rejected if reserved or sold). `shopId` moves it to another of your active shops |
| `DELETE` | `/api/items/{id}` | 🔒 Delete a listing (owner only) |
| `POST` | `/api/items/{id}/photos` | 🔒 Upload a photo (multipart, field `file`; JPEG/PNG/WebP, 5 MB, 8 max; owner only) |
| `GET` | `/api/items/{id}/photos` | List an item's photos |
| `DELETE` | `/api/items/{id}/photos/{photoId}` | 🔒 Delete a photo (owner only) |
| `POST` | `/api/items/{id}/favorite` | 🔒 Add to favourites (idempotent, not on your own listing) |
| `DELETE` | `/api/items/{id}/favorite` | 🔒 Remove from favourites (idempotent) |
| `GET` | `/api/users/me/favorites` | 🔒 My favourites, most recent first (paginated) |
| `POST` | `/api/items/{id}/reserve` | 🔒 "Réserver": reserve at the asking price for 48 h, no seller approval. `201` with the offer (born `Accepted`). `409` own item, not available, shop paused, `email_not_confirmed`, `phone_required`, `other_phone_missing`, or too many reservations |
| `POST` | `/api/items/{id}/offers` | 🔒 Make a price offer (body `{ "amount": 35 }`, below the asking price; one pending offer per buyer and item) |
| `GET` | `/api/items/{id}/offers` | 🔒 Offers received on a listing (seller only, paginated) |
| `GET` | `/api/users/me/offers` | 🔒 Offers I made, counter-offers waiting for my answer first, then most recent (paginated) |
| `GET` | `/api/users/me/received-offers?status=` | 🔒 Offers on all my items, those waiting for my answer first (paginated, optional `status` filter) |
| `POST` | `/api/offers/{id}/accept` | 🔒 Accept an offer: reserves the item at that price and declines the other pending offers. Only the party who did **not** propose the price (`403` otherwise) |
| `POST` | `/api/offers/{id}/decline` | 🔒 Decline an offer (same party as accept) |
| `POST` | `/api/offers/{id}/counter` | 🔒 `{ "amount": 45 }`: answer with another price (same party as accept). The offer becomes `Countered`; returns the new `Pending` offer, proposed by the other side |
| `GET` | `/api/items/{id}/contact` | 🔒 The OTHER person's phone (typed and `+261...` form, WhatsApp flag), only for the seller and the buyer while the item is reserved (`403` otherwise, `409` when nothing is reserved) |
| `GET` | `/api/users/me/reservations?role=` | 🔒 `role=Seller` (dashboard) or `Buyer` (my purchases), optional `status=Reserved\|Sold`: reserved items (soonest to expire first) then sold ones, with price, other party, `reservedAt`, `expiresAt`, `soldAt` |
| `POST` | `/api/items/{id}/cancel-reservation` | 🔒 `Reserved → Available`; the accepted offer becomes `Cancelled` (the seller or the buyer of the reservation; frees the buyer's slot) |
| `POST` | `/api/items/{id}/mark-sold` | 🔒 "Vente conclue": `Reserved → Sold` after the handover, or `Available → Sold` for an item sold elsewhere (seller only; pending offers are declined; `409` if already sold) |
| `POST` | `/api/items/{id}/checkout` | 🔒 Only when `Payments:Enabled` is `true` (`404` otherwise). Create (or reuse) a Stripe Checkout Session for a reserved item (buyer of the accepted offer only). Returns `{ "url": "..." }` to redirect the buyer to |
| `GET` | `/api/shops?page=` | Active shops (slug, name, last update), for the sitemap |
| `GET` | `/api/shops/{slug}` | Public storefront. `404` when unknown **or paused** |
| `GET` | `/api/shops/slug-available?slug=` | `{ available, reason, suggestion }` while typing. `reason`: `Invalid`, `Reserved` or `Taken`; `suggestion`: first free alternative (`mialy-2`) |
| `GET` | `/api/users/me/shops` | 🔒 My shops (every status) with `limit` and `used` |
| `POST` | `/api/shops` | 🔒 Create a shop. `201`; `409` limit reached or slug taken; `400` slug malformed or reserved |
| `GET` | `/api/shops/{id}/items?page=` | 🔒 Owner: every item of the shop, any status (reserved and sold included), even when the shop is paused |
| `PUT` | `/api/shops/{id}` | 🔒 Owner: name, slug, description, city, phone. `409` if the slug is taken |
| `POST` | `/api/shops/{id}/pause` · `/resume` | 🔒 Owner: hide / show the shop and its items (`204`, idempotent) |
| `DELETE` | `/api/shops/{id}` | 🔒 Owner: delete the shop and its available items. `409` while an item is reserved or has had a payment |
| `POST` | `/api/shops/{id}/logo` · `/banner` | 🔒 Owner: upload (multipart, field `file`; JPEG/PNG/WebP; 2 MB for the logo, 5 MB for the banner). Replaces the previous image |
| `DELETE` | `/api/shops/{id}/logo` · `/banner` | 🔒 Owner: remove the image (`204`) |
| `POST` | `/api/stripe/webhook` | Called by Stripe (no JWT, verified by the `Stripe-Signature` header). Idempotent: `Reserved → Sold` once the payment is confirmed |

🔒 = requires `Authorization: Bearer <token>`. Without a token the API answers `401`; with another user's token on someone else's listing, `403`.

**Reservations and negotiation** (payment is made in person, at handover)

- **Reserve**: `POST /api/items/{id}/reserve` takes the item at the asking price for 48 h. Every way of reserving (a buyer reserving, a seller accepting an offer, a buyer accepting a counter-offer) goes through one method in `OfferService` that takes a per-buyer lock, checks the limit and flips the item with a conditional `UPDATE`, so parallel requests can neither exceed the limit nor reserve the same item twice.
- **Limit**: `Reservations:MaxActivePerBuyer` (3). Counted: items still `Reserved` whose accepted offer is the buyer's. Cancelling, expiry and a completed sale free a slot.
- **Expiry**: `ReservationExpiry:Duration` (`2.00:00:00`; write days.hh:mm:ss, because .NET reads `48:00:00` as 48 **days**). A background worker puts expired items back on sale and cancels their offer.
- **Counter-offers**: each proposal is its own offer with `ProposedBy` (`Buyer` or `Seller`); only the other party can answer it. Prices converge: a seller's counter is above the buyer's price, a buyer's answer below the seller's, both under the asking price. One pending proposal per buyer and item.
- **Phone numbers**: needed to make an offer, reserve, accept or counter (declining needs none), and both numbers must exist before an item becomes reserved (`409` with `code` `phone_required` or `other_phone_missing`). They are never in a public DTO. `Services/PhoneNumbers.cs` builds the international form, assuming Madagascar (`261`) for numbers starting with `0`.
- **Online payment** is off (`Payments:Enabled: false`); the Stripe code stays, switched off, for later.
- **E-mails**: see "Accounts, sessions and e-mail" below.

**Accounts, sessions and e-mail**

- **Sessions**: a JWT lasts 7 days (`Jwt:ExpirationMinutes`: 10080) and can be revoked. It carries a `sstamp` claim, a SHA-256 fingerprint (never the raw value) of the account's Identity *security stamp*, compared with the database on every authenticated request (one column read). Changing or resetting the password, removing it, or `logout-all` change the stamp, so every older token gets `401`. Confirming an address or saving a phone number does not. A token issued before this existed has no `sstamp` and is refused: log in again once.
- **E-mail confirmation blocks actions, not login**: publishing, making an offer, reserving, accepting and countering answer `409` with `code: email_not_confirmed` (checked before the phone number). Declining, cancelling, "vente conclue", editing and logging in stay open. Accounts created before this rule stay unconfirmed until their owner uses the link, or "resend".
- **Tokens in links**: Identity's own tokens (reset: 1 hour, confirmation: 3 days, a dedicated provider named `EmailConfirmation`), re-encoded in URL-safe Base64 so a mail client cannot break the link, next to the account id (never the e-mail address).
- **Anti-spam**: at most one reset mail and one confirmation mail every 2 minutes per account (the welcome mail counts as a confirmation). There is no per-IP limit in the API, because every call comes from the Next.js server, hence from one IP.
- **Sign-in with Google** has five cases. A forged token or an address Google has not verified is `401`. An account already linked to this Google user (the `sub`) signs in. An existing account with the **same address** is linked, and when that account never confirmed its address the API confirms it **and removes its password**, which also ends its sessions: somebody may have registered with an address that is not theirs and chosen the password ("pre-hijacking"), and the real owner has just proved the address. "Forgot password" lets them choose a password afterwards. A new person without a `userName` gets `409` with a suggestion built like a shop slug (no accents, `-2` when taken); with one, an account without password and with a confirmed address is created.
- **Notifications** go to the person who did **not** act, only to a **confirmed** address, and never for a refused action (the mail is written in the transaction of the change): offer received (seller), counter-offer (the other party), price accepted or refused (whoever proposed it), reserved at the asking price (seller), offers closed because the item was reserved by someone else or sold (every buyer still waiting), reservation cancelled or expired, sale closed (buyer). Phone numbers are never written in a mail: it points to the page that shows them. Paying through Stripe sends nothing yet.
- **The outbox**: a mail row is created by `IEmailOutbox.Enqueue` *without saving*; the caller's own `SaveChanges` stores it with the business change. The worker takes rows with `FOR UPDATE SKIP LOCKED` and a 5-minute lease (two instances never send the same mail), erases the body once sent (it holds one-time links), and purges old rows. `EmailKind` values are stored as text, so adding a kind needs no migration.

**Shops**

Every listing belongs to one shop, and every shop to one user.

- **Limit**: `Shops:MaxPerUser` in `appsettings.json` (2 by default). Paused shops count. Changing it needs no code change, only a restart.
- **Slug** (`/b/{slug}`): 3 to 40 characters, lowercase letters, digits and single dashes, unique on the whole site, never one of `admin`, `api`, `compte`, `vendre`, `catalogue`, `connexion`, `inscription`, `aide`, `slug-available`. The rules live in `Services/ShopSlug.cs`.
- **Pause**: the storefront answers `404`, the items leave the catalogue and new offers are refused. A reservation or payment already in progress carries on.
- **Delete**: refused (`409`, the message suggests pausing) while an item is reserved or sold, or has had any payment, even an expired one. Otherwise the available items go with the shop.
- **Items**: `Item.SellerId` is kept and always equals the shop's owner, so offers, payments and ownership checks are unchanged. Offers, favourites and purchases belong to the account, not to a shop.
- **Migration `AddShops`** gives each existing seller an active shop named after their user name (slug made URL-safe, suffixed `-2`, `-3`... on a clash or a reserved word) and moves their items into it. Users without items get no shop. It is covered by `AddShopsMigrationTests`, which runs it on a database that already holds data.

**Catalogue query parameters** (`GET /api/items`)

| Parameter | Example | Notes |
|---|---|---|
| `q` | `q=robe` | Case-insensitive match on title or brand |
| `categoryId` | `categoryId=2` | Includes sub-categories |
| `minPrice` / `maxPrice` | `minPrice=10000` | |
| `condition` | `condition=NewWithTags` | `NewWithTags`, `NewWithoutTags`, `VeryGood`, `Good`, `Satisfactory` |
| `sellerId` | `sellerId=<guid>` | Only this seller's listings |
| `shopId` | `shopId=<guid>` | Only this shop's listings |
| `sort` | `sort=price_asc` | `newest` (default), `price_asc`, `price_desc` |
| `page` / `pageSize` | `page=2&pageSize=20` | `pageSize` max 100 |

Example:

```bash
curl "http://localhost:5088/api/items?q=nike&sort=price_asc"
```

### Request limits

Against brute force and floods, in the `RateLimiting` section of `appsettings.json`:

| What | Default | Counted per |
|---|---|---|
| Anonymous `/api/auth/*` routes (login, register, Google, forgot/reset password, confirm e-mail) | 10 requests / minute | IP address |
| Writes (`POST`/`PUT`/`DELETE` on items, offers, reservations, shops, photos, contact, checkout) | 60 requests / minute | signed-in user |
| Wrong passwords in a row before an account is locked | 10, for 15 minutes | account |

- Over the limit: `429` with a `Retry-After` header (seconds) and a problem-details body. Reads (`GET`) and the Stripe webhook are not limited.
- A locked account refuses even the right password, **with the same `401` as a wrong password** (nobody can tell that an account exists or is locked). It unlocks by itself after the lockout, or at once when its owner resets the password with the mailed link. A successful login resets the count.
- `RateLimiting:Enabled=false` switches the request limits off (the lockout stays on). The integration tests do this, and turn them on with tiny values in `RateLimitingTests`.
- **Behind a reverse proxy** the API sees the proxy's address, so every visitor would share one "per IP" budget. Before deploying, add `UseForwardedHeaders` (`X-Forwarded-For`) with the proxy in `KnownProxies`.

## Going to production: settings

Nothing is hard-coded for production: every setting below is an environment variable on the host (`Section__Key`, with a double underscore; arrays take an index: `Cors__AllowedOrigins__0`). Secrets never go in `appsettings.json`.

| Variable | What |
|---|---|
| `ConnectionStrings__Default` | PostgreSQL connection string |
| `Jwt__Key` | Signing key, at least 32 random characters |
| `Cors__AllowedOrigins__0` | Browser site allowed to call the API, e.g. `https://www.example.com` (no trailing slash). Empty list = none. Add `__1`, `__2`... for more. The Next.js site calls the API from its server, so this matters only for browser clients. |
| `Frontend__BaseUrl` | Public address of the Next.js site (links in e-mails) |
| `Stripe__SuccessUrl`, `Stripe__CancelUrl` | Return pages after a payment |
| `Database__MigrateOnStartup` | `true` on the first deploy and for every release that adds a migration: the API builds or updates the schema before it accepts requests (development always does, with demo data; production never loads demo data). Leave it off if you run `dotnet ef database update` yourself. |
| `PhotoStorage__Provider` | `R2` in production (default `Local` writes to the disk, which a PaaS erases at each deploy) |
| `PhotoStorage__R2__AccountId`, `__AccessKeyId`, `__SecretAccessKey`, `__Bucket`, `__PublicBaseUrl` | Cloudflare R2, see below. The API refuses to start with `R2` if one is empty. |

In the `Production` environment (`ASPNETCORE_ENVIRONMENT=Production`) the API **refuses to start**, and lists every problem at once, when: `Jwt__Key` has fewer than 32 characters or is the development key; `Frontend__BaseUrl` is not a public `https://` address (e.g. still `localhost`); `Email__Smtp__Host` is empty; or payments are enabled (`Payments__Enabled=true`) without the Stripe keys or with return URLs that are not public `https://` addresses. See `ProductionConfigurationCheck`.

### Photos on Cloudflare R2

1. Cloudflare dashboard > **R2** > create a bucket (e.g. `jp-photos`). Note the **account id** shown on the R2 page.
2. R2 > **Manage API tokens** > create a token with **Object Read & Write**, limited to that bucket. Keep the access key id and the secret: they are shown once.
3. In the bucket > **Settings** > **Custom domains** > connect `images.<your domain>` (the domain must be on Cloudflare). That is `PhotoStorage__R2__PublicBaseUrl` (`https://images.<your domain>`).
4. Set the variables above. Locally: `dotnet user-secrets set "PhotoStorage:R2:SecretAccessKey" "..."` (same for the other keys) and `PhotoStorage:Provider` = `R2`.
5. On the Next.js site, set `PHOTOS_BASE_URL=https://images.<your domain>` so the image optimiser accepts that address.

Files are named with a generated id and served with a one-year cache. Photos uploaded before the switch (`/uploads/...`) stay on the old disk: switch before going live, or copy them to the bucket and update their URLs.

## Project structure

```
src/JP.Api/
├── Controllers/   HTTP endpoints (Auth, Users, Shops, Items, Categories, Offers, Payments, Stripe webhook)
├── Services/      Business rules (shops, slugs, offers, reservations, Stripe payments, image format check) and JWT creation
│   ├── Mailing/       Outbox, SMTP sender and worker, mail layout and texts (account, negotiation), links, notifications
│   └── GoogleSignIn/  ID token verification (behind an interface, faked in tests) and the sign-in rules
├── Dtos/          Request/response models, kept separate from entities
├── Entities/      Domain model: User, Shop, Category, Item, ItemPhoto, Offer, Payment, OutboxEmail, enums
├── Data/          AppDbContext (EF Core mapping) and demo seed data
├── Migrations/    EF Core migrations
└── Program.cs     Service registration and HTTP pipeline
```

## Design notes

- **DTOs instead of entities** in the API, so the public contract is independent from the database schema and requests are validated with data annotations.
- **Projections to DTOs** (`.Select(...)`) so EF Core only reads the columns it needs, and `AsNoTracking()` on read-only queries.
- **Enums stored as text** in the database for readable data.
- **Database-level constraints**: unique indexes on email, username and category slug; restricted deletes on categories.

## Useful commands

```bash
dotnet tool restore                          # installs dotnet-ef (local tool)
cd src/JP.Api
dotnet ef migrations add <MigrationName>     # after changing an entity
dotnet ef database update                    # apply migrations manually
```

## Roadmap

**Step 2 — Accounts & security**
- [x] ASP.NET Core Identity + JWT authentication
- [x] Seller taken from the token instead of the request body
- [x] Only the owner can edit or delete a listing
- [x] Public seller profile
- [x] Unique index on email (database-level guarantee)
- [x] 7-day sessions that can be revoked (security stamp), "log out of every device"
- [x] E-mail outbox with a background worker over SMTP (Mailpit in development, Resend)
- [x] Forgot password, e-mail confirmation (required to trade), welcome mail
- [x] Sign-in with Google
- [x] Notifications for offers and reservations
- [ ] Unsubscribe link or notification preferences
- [ ] Production: persist the ASP.NET Data Protection keys, or every reset and confirmation link stops working at each restart
- [ ] Production: verify the site's domain in Resend and change `Email:FromAddress`

**Step 3 — Marketplace core**
- [x] Photo upload to local storage
- [x] Photo storage in the cloud (Cloudflare R2, `PhotoStorage:Provider`)
- [x] Favourites
- [ ] Real-time buyer ↔ seller chat with SignalR
- [x] Price offers

**Step 4 — Purchase flow**
- [x] Order state machine: `Available → Reserved → Sold`
- [x] Stripe payment (test mode) with idempotent webhook (Checkout Session, `Stripe:Currency` setting, automatic refund if paid after the reservation ended)
- [x] Automatic reservation expiry with a `BackgroundService` (`ReservationExpiry` settings: `Duration` 48h, `CheckInterval` 5 min)
- [x] Pay in person: reserve at the asking price, counter-offers, 3 active reservations per buyer, phone numbers shared during a reservation, "vente conclue", seller dashboard data
- [ ] Ratings and reviews

**Step 5 — Production quality**
- [ ] Unit and integration tests (xUnit, Testcontainers)
- [ ] CI with GitHub Actions
- [ ] Dockerfile and deployment (including `UseForwardedHeaders`, so the per-IP request limits see the real visitor and not the reverse proxy)
- [ ] Next.js front end