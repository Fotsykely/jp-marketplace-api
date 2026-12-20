using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using JP.Api.Data;
using JP.Api.Entities;
using JP.Api.Services;
using JP.Api.Services.GoogleSignIn;
using JP.Api.Services.Mailing;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// Online, refuse to start with settings meant for a laptop (demo key, links to localhost, no mail server...)
if (builder.Environment.IsProduction()) ProductionConfigurationCheck.EnsureValid(builder.Configuration);

// Read right now (not through IOptions): Identity's lockout and the rate limiter are configured below
var rateLimits = builder.Configuration.GetSection(RateLimitOptions.SectionName).Get<RateLimitOptions>()
    ?? new RateLimitOptions();

// --- Services (the equivalent of Spring's @Bean / @Configuration) ---
builder.Services.AddDbContext<AppDbContext>(opt =>
    opt.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

// Identity: user management + password hashing. AddIdentityCore is the lightweight
// version for APIs (no cookies, no login pages). JWT comes in the next step.
builder.Services.AddIdentityCore<User>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Password.RequiredLength = 8;
        // Too many wrong passwords in a row lock the account for a while (see AuthController.Login)
        o.Lockout.AllowedForNewUsers = true;
        o.Lockout.MaxFailedAccessAttempts = rateLimits.Lockout.MaxFailedAttempts;
        o.Lockout.DefaultLockoutTimeSpan = rateLimits.Lockout.Duration;
        // The confirmation link has its own provider, so it can last longer than a password reset link
        o.Tokens.EmailConfirmationTokenProvider = EmailConfirmationTokenProviderOptions.ProviderName;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    // Generates and checks the one-time tokens of the links in mails (password reset, e-mail confirmation)
    .AddDefaultTokenProviders()
    .AddTokenProvider<EmailConfirmationTokenProvider<User>>(EmailConfirmationTokenProviderOptions.ProviderName);

// The links of the e-mails (password reset, confirmation) are signed with keys. By default those keys live in memory or
// on the disk of the server: a restart or a redeploy (and a second instance) would make every link already mailed fail.
// They are kept in the database instead.
builder.Services.AddDataProtection()
    .SetApplicationName("jp-marketplace-api")
    .PersistKeysToDbContext<AppDbContext>();

// Lifespans of the links (the mails quote the same values): reset 1 hour, confirmation 3 days
builder.Services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = AccountEmails.PasswordResetLifespan);
builder.Services.Configure<EmailConfirmationTokenProviderOptions>(o => o.TokenLifespan = AccountEmails.EmailConfirmationLifespan);

// JWT: read the "Jwt" settings, then tell ASP.NET how to validate incoming tokens
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<IOfferService, OfferService>();

// Reservations that nobody pays go back on sale after a while (see appsettings)
builder.Services.Configure<ReservationExpiryOptions>(builder.Configuration.GetSection(ReservationExpiryOptions.SectionName));
builder.Services.AddScoped<IReservationService, ReservationService>();
// ... and a buyer cannot hold more than a few at once (see the "Reservations" section)
builder.Services.Configure<ReservationLimitOptions>(builder.Configuration.GetSection(ReservationLimitOptions.SectionName));
builder.Services.AddHostedService<ReservationExpiryWorker>();

// E-mails: services put them in the outbox (same transaction as their change), a worker sends them over SMTP
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.SectionName));
builder.Services.Configure<EmailOutboxOptions>(builder.Configuration.GetSection(EmailOutboxOptions.SectionName));
// Where the links of the mails point to (the Next.js site)
builder.Services.Configure<FrontendOptions>(builder.Configuration.GetSection(FrontendOptions.SectionName));
builder.Services.AddScoped<AccountLinks>();
builder.Services.AddScoped<IEmailOutbox, EmailOutboxService>();
// Tells people by e-mail what happened to their offers and reservations (see NotificationService)
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<EmailOutboxProcessor>();
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddHostedService<EmailOutboxWorker>();

// "Continue with Google": the front end sends the ID token, the API checks it (see the "Google" section of appsettings)
builder.Services.Configure<GoogleOptions>(builder.Configuration.GetSection(GoogleOptions.SectionName));
builder.Services.AddSingleton<IGoogleIdTokenVerifier, GoogleIdTokenVerifier>();
builder.Services.AddScoped<GoogleSignInService>();

// How many shops a user may own (see the "Shops" section of appsettings)
builder.Services.Configure<ShopOptions>(builder.Configuration.GetSection(ShopOptions.SectionName));
builder.Services.AddScoped<IShopService, ShopService>();

// Online payment is switched off by default (see the "Payments" section of appsettings)
builder.Services.Configure<PaymentsOptions>(builder.Configuration.GetSection(PaymentsOptions.SectionName));

// Stripe: keys come from user-secrets (Stripe:SecretKey, Stripe:WebhookSecret)
builder.Services.Configure<StripeOptions>(builder.Configuration.GetSection(StripeOptions.SectionName));
Stripe.StripeConfiguration.ApiKey = builder.Configuration[$"{StripeOptions.SectionName}:SecretKey"];
builder.Services.AddScoped<IPaymentService, PaymentService>();

var jwt = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()
    ?? throw new InvalidOperationException("Missing 'Jwt' configuration section.");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false; // keep claim names as written ("sub", "unique_name")
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = jwt.Issuer,
            ValidateAudience = true, ValidAudience = jwt.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
            NameClaimType = JwtRegisteredClaimNames.UniqueName
        };
        // Sessions last a week, so they must be revocable: check the account's security stamp on every request
        o.Events = new JwtBearerEvents { OnTokenValidated = SessionValidation.ValidateAsync };
    });
builder.Services.AddAuthorization();

// Photo storage: controllers depend on IPhotoStorage; the "PhotoStorage:Provider" setting picks the
// implementation: "Local" (disk, development) or "R2" (Cloudflare R2, production).
// Read right now: the choice is made at startup, and R2 must refuse to start when it is half configured.
builder.Services.Configure<PhotoStorageOptions>(builder.Configuration.GetSection(PhotoStorageOptions.SectionName));
var photoOptions = builder.Configuration.GetSection(PhotoStorageOptions.SectionName).Get<PhotoStorageOptions>()
    ?? new PhotoStorageOptions();
if (photoOptions.UsesR2)
{
    var r2 = photoOptions.R2;
    var missing = new Dictionary<string, string>
    {
        ["AccountId"] = r2.AccountId, ["AccessKeyId"] = r2.AccessKeyId, ["SecretAccessKey"] = r2.SecretAccessKey,
        ["Bucket"] = r2.Bucket, ["PublicBaseUrl"] = r2.PublicBaseUrl
    }.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => $"PhotoStorage:R2:{kv.Key}").ToArray();
    if (missing.Length > 0)
        throw new InvalidOperationException(
            $"PhotoStorage:Provider is \"R2\" but these settings are empty: {string.Join(", ", missing)}.");
    builder.Services.AddSingleton<IPhotoStorage, R2PhotoStorage>();
}
else if (string.Equals(photoOptions.Provider, PhotoStorageOptions.LocalProvider, StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<IPhotoStorage, LocalPhotoStorage>();
}
else
{
    throw new InvalidOperationException(
        $"PhotoStorage:Provider \"{photoOptions.Provider}\" is unknown: use \"{PhotoStorageOptions.LocalProvider}\" or \"{PhotoStorageOptions.R2Provider}\".");
}

builder.Services.AddControllers()
    // Enums as text in the JSON ("VeryGood" instead of 2)
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

// Request limits. Two named policies, applied with [EnableRateLimiting("...")] on the controllers:
//   "auth"   anonymous /api/auth routes, counted per IP address (the caller has no account yet)
//   "writes" POST/PUT/DELETE, counted per signed-in user (falls back to the IP address)
// When RateLimiting:Enabled is false the policies still exist but let everything through.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (context, ct) =>
    {
        var http = context.HttpContext;
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay)
            ? (int)Math.Ceiling(delay.TotalSeconds)
            : (int?)null;
        if (retryAfter is not null) http.Response.Headers.RetryAfter = retryAfter.Value.ToString();

        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await http.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = retryAfter is null
                ? "Trop de requêtes. Réessayez dans un instant."
                : $"Trop de requêtes. Réessayez dans {retryAfter} secondes."
        }, ct);
    };

    o.AddPolicy("auth", http => rateLimits.Enabled
        ? RateLimitPartition.GetFixedWindowLimiter(
            "ip:" + http.Connection.RemoteIpAddress,
            _ => FixedWindow(rateLimits.Auth))
        : RateLimitPartition.GetNoLimiter("off"));

    o.AddPolicy("writes", http => rateLimits.Enabled
        ? RateLimitPartition.GetFixedWindowLimiter(
            http.User.FindFirstValue(JwtRegisteredClaimNames.Sub) is { } userId
                ? "user:" + userId
                : "ip:" + http.Connection.RemoteIpAddress,
            _ => FixedWindow(rateLimits.Writes))
        : RateLimitPartition.GetNoLimiter("off"));

    static FixedWindowRateLimiterOptions FixedWindow(RateLimitOptions.WindowLimit limit) => new()
    {
        PermitLimit = limit.PermitLimit,
        Window = limit.Window,
        QueueLimit = 0 // refuse right away instead of making the caller wait
    };
});

// Browser sites allowed to call the API: the list comes from the "Cors" section (nothing is hard-coded).
// Read right now, because the policy is built at startup. An empty list allows no browser site.
var corsOptions = builder.Configuration.GetSection(CorsOptions.SectionName).Get<CorsOptions>() ?? new CorsOptions();
var corsOrigins = corsOptions.AllowedOrigins
    .Select(o => o.Trim().TrimEnd('/'))
    .Where(o => o.Length > 0)
    .ToArray();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (corsOrigins.Length > 0) p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod();
}));

var app = builder.Build();

// --- Database schema ---
// Development always migrates; elsewhere only with Database__MigrateOnStartup=true (see the README).
// It runs before the app accepts any request: the schema is ready when the first one arrives.
if (DatabaseStartup.ShouldMigrate(app.Environment, app.Configuration))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

// --- HTTP pipeline ---
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();                // OpenAPI JSON: /openapi/v1.json
    app.MapScalarApiReference();     // Test UI: /scalar

    // Demo data (development only: never in production)
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await SeedData.SeedAsync(db, scope.ServiceProvider.GetRequiredService<UserManager<User>>());
}

app.UseExceptionHandler();

// Local storage only: serve uploaded photos, /uploads/xxx.jpg -> <content root>/uploads/xxx.jpg.
// With R2 the bucket is public on its own address, so the API serves no file.
if (!photoOptions.UsesR2)
{
    var photoDir = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, photoOptions.Directory));
    Directory.CreateDirectory(photoDir);
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(photoDir),
        RequestPath = photoOptions.RequestPath
    });
}

app.UseCors();
app.UseAuthentication(); // who are you? (reads the token)
app.UseAuthorization();  // are you allowed? ([Authorize])
app.UseRateLimiter();    // after authentication: the "writes" limit is counted per user
app.MapControllers();

app.Run();

// Makes the auto-generated Program class visible to the test projects (WebApplicationFactory<Program>)
public partial class Program;
