# JP — Peer-to-Peer Marketplace API

A REST API for a peer-to-peer marketplace (think Vinted) where individuals buy and sell items, mostly pre-owned but new ones too, built with **ASP.NET Core 10**, **Entity Framework Core** and **PostgreSQL**.

## Tech stack

| Layer | Technology |
|---|---|
| Runtime / framework | .NET 10, ASP.NET Core Web API (controllers) |
| Data access | Entity Framework Core 10 + Npgsql |
| Database | PostgreSQL 17 |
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

These are local development credentials only. Real secrets (JWT keys, payment keys) will go through `dotnet user-secrets`, never in the repository.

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

### 3. Run the API

```bash
dotnet run --project src/JP.Api --launch-profile http
```

In the Development environment the app applies the EF Core migrations and inserts demo data (categories, two users with one shop each, three items) on startup.

- Interactive API docs: <http://localhost:5088/scalar>
- OpenAPI spec: <http://localhost:5088/openapi/v1.json>

## API

| Method | Endpoint | Description |
|---|---|---|
| `POST` | `/api/auth/register` | Create an account, returns a JWT |
| `POST` | `/api/auth/login` | Log in with user name or email, returns a JWT |
| `GET` | `/api/auth/me` | 🔒 Current account, with my phone number and whether it is on WhatsApp |
| `PUT` | `/api/users/me/contact` | 🔒 `{ "phoneNumber": "034 12 345 67", "isWhatsApp": true }`. Private; cannot be removed. `400` on an invalid number |
| `GET` | `/api/users/{id}` | Public seller profile (no email) with the list of their active shops |
| `GET` | `/api/categories` | List categories (two-level hierarchy) |
| `GET` | `/api/items` | Search the catalogue (filters, sorting, pagination) |
| `GET` | `/api/items/{id}` | Item details |
| `POST` | `/api/items` | 🔒 Create a listing from one of your shops (`shopId` required; `403` if the shop is not yours, `409` if it is paused) |
| `PUT` | `/api/items/{id}` | 🔒 Update a listing (owner only, rejected if reserved or sold). `shopId` moves it to another of your active shops |
| `DELETE` | `/api/items/{id}` | 🔒 Delete a listing (owner only) |
| `POST` | `/api/items/{id}/photos` | 🔒 Upload a photo (multipart, field `file`; JPEG/PNG/WebP, 5 MB, 8 max; owner only) |
| `GET` | `/api/items/{id}/photos` | List an item's photos |
| `DELETE` | `/api/items/{id}/photos/{photoId}` | 🔒 Delete a photo (owner only) |
| `POST` | `/api/items/{id}/favorite` | 🔒 Add to favourites (idempotent, not on your own listing) |
| `DELETE` | `/api/items/{id}/favorite` | 🔒 Remove from favourites (idempotent) |
| `GET` | `/api/users/me/favorites` | 🔒 My favourites, most recent first (paginated) |
| `POST` | `/api/items/{id}/reserve` | 🔒 "Réserver": reserve at the asking price for 48 h, no seller approval. `201` with the offer (born `Accepted`). `409` own item, not available, shop paused, `phone_required`, `other_phone_missing`, or too many reservations |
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

## Project structure

```
src/JP.Api/
├── Controllers/   HTTP endpoints (Auth, Users, Shops, Items, Categories, Offers, Payments, Stripe webhook)
├── Services/      Business rules (shops, slugs, offers, reservations, Stripe payments, image format check) and JWT creation
├── Dtos/          Request/response models, kept separate from entities
├── Entities/      Domain model: User, Shop, Category, Item, ItemPhoto, Offer, Payment, enums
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

**Step 3 — Marketplace core**
- [x] Photo upload to local storage
- [ ] Photo storage in the cloud (blob storage)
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
- [ ] Dockerfile and deployment
- [ ] Next.js front end