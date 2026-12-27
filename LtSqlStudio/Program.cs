using System.Globalization;
using System.Security.Claims;
using LtSqlStudio.Models;
using LtSqlStudio.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;
using MySqlConnector;

var builder = WebApplication.CreateBuilder(args);

// Netinkamas užklausos turinys visada mestų BadHttpRequestException (žr. klaidų apdorojimą žemiau),
// o ne tik Development aplinkoje.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);

builder.Services.Configure<AiOptions>(builder.Configuration.GetSection("Ai"));
builder.Services.Configure<GeminiOptions>(builder.Configuration.GetSection("Gemini"));
builder.Services.Configure<ClaudeOptions>(builder.Configuration.GetSection("Anthropic"));
builder.Services.Configure<MySqlOptions>(builder.Configuration.GetSection("MySql"));
builder.Services.Configure<LimitsOptions>(builder.Configuration.GetSection("Limits"));

builder.Services.AddSingleton<MySqlConnections>();
builder.Services.AddSingleton<QueryLogger>();
builder.Services.AddSingleton<UserStore>();
builder.Services.AddSingleton<PasswordHasher>();
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddSingleton<AskThrottle>();
builder.Services.AddSingleton<AuthService>();
builder.Services.AddSingleton<DatabaseManager>();
builder.Services.AddSingleton<QueryExecutor>();
builder.Services.AddSingleton<ChangeService>();
builder.Services.AddSingleton<AdminService>();
builder.Services.AddHttpClient<GeminiSqlTranslator>(client => client.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddHttpClient<ClaudeSqlTranslator>(client => client.Timeout = TimeSpan.FromSeconds(60));

// Kuris DI tiekėjas naudojamas, nusprendžia nustatymas „Ai:Provider“ (Gemini arba Claude).
builder.Services.AddTransient<ISqlTranslator>(services =>
{
    var provider = services.GetRequiredService<IOptions<AiOptions>>().Value.Provider?.Trim() ?? "";
    return provider.ToLowerInvariant() switch
    {
        "" or "gemini" or "google" => (ISqlTranslator)services.GetRequiredService<GeminiSqlTranslator>(),
        "claude" or "anthropic" => (ISqlTranslator)services.GetRequiredService<ClaudeSqlTranslator>(),
        _ => throw new InvalidOperationException(
            $"Nežinomas DI tiekėjas „{provider}“. Nustatyme „Ai:Provider“ galimos reikšmės: Gemini arba Claude.")
    };
});

builder.Services.AddTransient<NlQueryService>();
builder.Services.AddSingleton<RecordService>();
builder.Services.AddSingleton<SystemBuilder>();
builder.Services.AddTransient<CommandService>();

// ---- Prisijungimas: slapukas (HttpOnly, SameSite=Lax), galiojimas tikrinamas kiekvienoje užklausoje ----
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "ltsql.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;

        // API neperkelia į prisijungimo puslapį – grąžina JSON klaidą, kurią parodo sąsaja.
        options.Events.OnRedirectToLogin = ctx => WriteAuthError(ctx.HttpContext, 401, "Reikia prisijungti.");
        options.Events.OnRedirectToAccessDenied = ctx => WriteAuthError(ctx.HttpContext, 403, "Neturite teisių šiam veiksmui.");

        // Jei vartotojas ištrintas, išjungtas arba jam pakeistas slaptažodis / rolė, sena sesija nebegalioja.
        options.Events.OnValidatePrincipal = async ctx =>
        {
            UserRecord? user = null;
            if (long.TryParse(ctx.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id))
                user = ctx.HttpContext.RequestServices.GetRequiredService<UserStore>().FindById(id);

            var stamp = ctx.Principal?.FindFirst("stamp")?.Value;
            if (user is null || !user.IsActive || user.SecurityStamp != stamp)
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });

builder.Services.AddAuthorization(options =>
    options.AddPolicy("Admin", policy => policy.RequireRole(UserRecord.AdminRole)));

var app = builder.Build();

// ---- Vieninga klaidų apdorojimo vieta: visos klaidos grąžinamos kaip { "error": "..." } ----
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        // Naršyklė nutraukė užklausą – nieko daugiau daryti nereikia.
    }
    catch (ValidationException ex)
    {
        await WriteError(context, ex.StatusCode, ex.Message, ex.Fields);
    }
    catch (UserFacingException ex)
    {
        await WriteError(context, ex.StatusCode, ex.Message);
    }
    catch (MySqlException ex)
    {
        await WriteError(context, MySqlErrors.StatusFor(ex), MySqlErrors.Describe(ex));
    }
    catch (BadHttpRequestException)
    {
        await WriteError(context, 400, "Netinkama užklausos forma.");
    }
    catch (Exception ex)
    {
        context.RequestServices.GetRequiredService<ILogger<Program>>()
            .LogError(ex, "Netikėta klaida apdorojant {Path}", context.Request.Path);
        await WriteError(context, 500, "Įvyko netikėta serverio klaida.");
    }
});

static async Task WriteError(HttpContext context, int status, string message, IReadOnlyDictionary<string, string>? fields = null)
{
    if (context.Response.HasStarted)
        return;

    context.Response.StatusCode = status;
    if (fields is null)
        await context.Response.WriteAsJsonAsync(new { error = message });
    else
        await context.Response.WriteAsJsonAsync(new { error = message, fields });
}

static Task WriteAuthError(HttpContext context, int status, string message)
{
    context.Response.StatusCode = status;
    return context.Response.WriteAsJsonAsync(new { error = message });
}

// ---- Saugos antraštės ir apsauga nuo užklausų klastojimo (CSRF) ----
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";
    headers["Referrer-Policy"] = "same-origin";
    headers["Content-Security-Policy"] =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
        "font-src https://fonts.gstatic.com; img-src 'self' data:; connect-src 'self'; " +
        "frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    // Visos keičiančios API užklausos privalo turėti šią antraštę. Kitos svetainės jos negali pridėti
    // be CORS leidimo, todėl svetima svetainė negali „už jus“ siųsti užklausų.
    var method = context.Request.Method;
    if (context.Request.Path.StartsWithSegments("/api")
        && !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method)
        && context.Request.Headers["X-Requested-With"] != "ltsql")
    {
        throw new UserFacingException("Netinkama užklausa.", 403);
    }

    await next();
});

// ---- Paleidimo metu patikriname ryšį su MySQL ir paruošiame lenteles ----
// Jei MySQL dar nepaleistas, programa vis tiek startuoja, o konsolėje (ir puslapyje) matysite, ką daryti.
{
    var startupLog = app.Services.GetRequiredService<ILogger<Program>>();
    try
    {
        var users = app.Services.GetRequiredService<UserStore>();
        users.EnsureCreated();
        app.Services.GetRequiredService<QueryLogger>().EnsureCreated();
        startupLog.LogInformation("MySQL: ryšys veikia, lentelės users ir query_log paruoštos.");

        if (users.Count() == 0)
            startupLog.LogInformation("Vartotojų dar nėra: pirmas užsiregistravęs vartotojas taps administratoriumi.");
    }
    catch (MySqlException ex)
    {
        startupLog.LogError("MySQL: {Message} (techninė informacija: {Detail})", MySqlErrors.Describe(ex), ex.Message);
    }
    catch (Exception ex)
    {
        startupLog.LogError(ex, "MySQL: nepavyko paruošti duomenų bazės.");
    }

    // ---- Parodome, kuris DI tiekėjas naudojamas ir ar nurodytas API raktas ----
    try
    {
        var translator = app.Services.GetRequiredService<ISqlTranslator>();
        if (translator.HasApiKey)
            startupLog.LogInformation("DI: {Provider}, modelis {Model}, API raktas nustatytas.", translator.Provider, translator.Model);
        else
            startupLog.LogWarning(
                "DI: {Provider}, modelis {Model}, bet API raktas NENUSTATYTAS – klausimai lietuviškai neveiks. Žr. README.md (skyrius „DI raktas“).",
                translator.Provider, translator.Model);
    }
    catch (Exception ex)
    {
        startupLog.LogError("DI: {Message}", ex.Message);
    }
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();

// ---- Kieno duomenimis dirbama: pats vartotojas, o administratorius – ir kito (?as=id) ----
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true && context.Request.Path.StartsWithSegments("/api"))
    {
        var actorId = long.Parse(context.User.FindFirst(ClaimTypes.NameIdentifier)!.Value, CultureInfo.InvariantCulture);
        var isAdmin = context.User.IsInRole(UserRecord.AdminRole);
        var ownerId = actorId;

        var requested = context.Request.Query["as"].ToString();
        if (requested.Length > 0)
        {
            if (!isAdmin)
                throw new UserFacingException("Neturite teisių šiam veiksmui.", 403);

            if (!long.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out var target))
                throw new UserFacingException("Netinkamas vartotojo numeris.");

            if (target != actorId)
            {
                var exists = context.RequestServices.GetRequiredService<UserStore>().FindById(target) is not null;
                if (!exists)
                    throw new UserFacingException("Vartotojas nerastas.", 404);
                ownerId = target;
            }
        }

        context.Items[typeof(RequestScope)] = new RequestScope(
            actorId, context.User.Identity?.Name ?? "", isAdmin, ownerId);
    }

    await next();
});

static async Task SignInUser(HttpContext http, UserRecord user, bool persistent)
{
    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, user.Id.ToString(CultureInfo.InvariantCulture)),
        new(ClaimTypes.Name, user.Username),
        new(ClaimTypes.Role, user.Role),
        new("stamp", user.SecurityStamp)
    };

    var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    await http.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme, principal,
        new AuthenticationProperties { IsPersistent = persistent });
}

static UserRecord CurrentUser(HttpContext http, UserStore users)
{
    if (long.TryParse(http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id))
    {
        var user = users.FindById(id);
        if (user is not null)
            return user;
    }

    throw new UserFacingException("Reikia prisijungti.", 401);
}

static void EnforceAskLimit(AskThrottle throttle, LimitsOptions limits, long userId)
{
    if (!throttle.TryAcquire(userId, limits.AskPerMinute, TimeSpan.FromMinutes(1), out var wait))
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
        throw new UserFacingException($"Per daug klausimų per trumpą laiką. Palaukite {seconds} s.", 429);
    }
}

// =====================================================================
//  Paskyra: registracija, prisijungimas, atsijungimas
// =====================================================================
var auth = app.MapGroup("/api/auth");

auth.MapGet("status", (UserStore users) => Results.Ok(new { hasUsers = users.Count() > 0 }));

auth.MapGet("me", (HttpContext http, UserStore users, IOptions<LimitsOptions> limits) =>
{
    PublicUser? user = null;
    if (http.User.Identity?.IsAuthenticated == true
        && long.TryParse(http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id))
    {
        user = users.FindById(id)?.ToPublic();
    }

    return Results.Ok(new MeResponse(user, limits.Value.MaxDatabasesPerUser, limits.Value.AskPerMinute));
});

auth.MapPost("register", async (RegisterRequest req, HttpContext http, AuthService service) =>
{
    var user = service.Register(req);
    await SignInUser(http, user, persistent: true);
    return Results.Ok(user.ToPublic());
});

auth.MapPost("login", async (LoginRequest req, HttpContext http, AuthService service) =>
{
    var ip = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    var user = service.Login(req, ip);
    await SignInUser(http, user, req.Remember);
    return Results.Ok(user.ToPublic());
});

auth.MapPost("logout", async (HttpContext http) =>
{
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.NoContent();
});

auth.MapPost("change-password", async (ChangePasswordRequest req, HttpContext http, UserStore users, AuthService service) =>
{
    var user = CurrentUser(http, users);
    service.ChangePassword(user, req);

    // Slaptažodžio keitimas atnaujina saugos žymą, todėl čia pat išduodame naują sesiją – vartotojas lieka prisijungęs.
    var persistent = (await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme))
        .Properties?.IsPersistent ?? false;
    await SignInUser(http, users.FindById(user.Id) ?? user, persistent);
    return Results.NoContent();
}).RequireAuthorization();

// =====================================================================
//  Visa kita – tik prisijungusiems
// =====================================================================
var api = app.MapGroup("/api").RequireAuthorization();
var dbs = api.MapGroup("/databases");

// ---- Duomenų bazės ----
dbs.MapGet("", (HttpContext http, DatabaseManager m) => Results.Ok(m.ListDatabases(http.Scope().OwnerId)));

dbs.MapPost("", (NameRequest req, HttpContext http, DatabaseManager m) =>
{
    var scope = http.Scope();
    m.CreateDatabase(scope.OwnerId, req.Name, enforceLimit: !scope.IsAdmin);
    return Results.Ok(new { name = req.Name });
});

dbs.MapPost("sample", (HttpContext http, DatabaseManager m) =>
{
    var scope = http.Scope();
    return Results.Ok(new { name = m.CreateSampleDatabase(scope.OwnerId, enforceLimit: !scope.IsAdmin) });
});

// Duomenų bazė su lentele, stulpeliais ir eilutėmis – kuriama DI skydelyje (po patvirtinimo naršyklėje)
dbs.MapPost("build", (CreateDatabaseSpec spec, HttpContext http, DatabaseManager m) =>
{
    var scope = http.Scope();
    return Results.Ok(m.CreateDatabaseFromSpec(scope.OwnerId, spec, enforceLimit: !scope.IsAdmin));
});

// Informacinė sistema (kelios susijusios lentelės): iš šablono arba pagal aprašą
dbs.MapPost("system", (SystemRequest req, HttpContext http, SystemBuilder systems) =>
{
    var scope = http.Scope();
    var spec = systems.Resolve(req);
    return Results.Ok(systems.Create(scope.OwnerId, spec, enforceLimit: !scope.IsAdmin));
});

dbs.MapDelete("{db}", (string db, HttpContext http, DatabaseManager m) =>
{
    m.DeleteDatabase(http.Scope().OwnerId, db);
    return Results.NoContent();
});

dbs.MapGet("{db}/schema", (string db, HttpContext http, DatabaseManager m) =>
    Results.Ok(m.GetSchema(http.Scope().OwnerId, db)));

// ---- Lentelės ----
dbs.MapPost("{db}/tables", (string db, CreateTableRequest req, HttpContext http, DatabaseManager m) =>
{
    m.CreateTable(http.Scope().OwnerId, db, req);
    return Results.Ok(new { name = req.Name });
});

dbs.MapPut("{db}/tables/{table}", (string db, string table, RenameRequest req, HttpContext http, DatabaseManager m) =>
{
    m.RenameTable(http.Scope().OwnerId, db, table, req.NewName);
    return Results.Ok(new { name = req.NewName });
});

dbs.MapDelete("{db}/tables/{table}", (string db, string table, HttpContext http, DatabaseManager m) =>
{
    m.DropTable(http.Scope().OwnerId, db, table);
    return Results.NoContent();
});

// ---- Stulpeliai ----
dbs.MapPost("{db}/tables/{table}/columns",
    (string db, string table, ColumnDefinition req, HttpContext http, DatabaseManager m) =>
    {
        m.AddColumn(http.Scope().OwnerId, db, table, req);
        return Results.Ok(new { name = req.Name });
    });

dbs.MapPut("{db}/tables/{table}/columns/{column}",
    (string db, string table, string column, RenameRequest req, HttpContext http, DatabaseManager m) =>
    {
        m.RenameColumn(http.Scope().OwnerId, db, table, column, req.NewName);
        return Results.Ok(new { name = req.NewName });
    });

dbs.MapDelete("{db}/tables/{table}/columns/{column}",
    (string db, string table, string column, HttpContext http, DatabaseManager m) =>
    {
        m.DropColumn(http.Scope().OwnerId, db, table, column);
        return Results.NoContent();
    });

// ---- Eilutės ----
// Eilutės: puslapiavimas, neprivalomas filtras (JSON), rikiavimas ir „tik pirmi N“. Filtras tikrinamas pagal schemą.
dbs.MapGet("{db}/tables/{table}/rows",
    (string db, string table, int? page, int? pageSize, string? filter, string? sort, string? dir, int? limit,
        HttpContext http, RecordService records) =>
    {
        var spec = RecordFilters.ParseSpec(filter);
        SortSpec? order = string.IsNullOrWhiteSpace(sort)
            ? null
            : new SortSpec(sort, string.Equals(dir, "desc", StringComparison.OrdinalIgnoreCase) ? "desc" : "asc");
        return Results.Ok(records.GetRows(
            http.Scope().OwnerId, db, table, page ?? 1, pageSize ?? 50, spec, order, limit));
    });

dbs.MapPost("{db}/tables/{table}/rows",
    (string db, string table, RowValuesRequest req, HttpContext http, DatabaseManager m) =>
        Results.Ok(new { id = m.InsertRow(http.Scope().OwnerId, db, table, req.Values) }));

dbs.MapPut("{db}/tables/{table}/rows/{id:long}",
    (string db, string table, long id, RowValuesRequest req, HttpContext http, DatabaseManager m) =>
    {
        m.UpdateRow(http.Scope().OwnerId, db, table, id, req.Values);
        return Results.Ok(new { id });
    });

dbs.MapDelete("{db}/tables/{table}/rows/{id:long}",
    (string db, string table, long id, HttpContext http, DatabaseManager m) =>
    {
        m.DeleteRow(http.Scope().OwnerId, db, table, id);
        return Results.NoContent();
    });

// ---- Užklausos vienoje bazėje ----

// Klausimas lietuvių kalba -> DI sugeneruota SQL -> rezultatai
dbs.MapPost("{db}/ask",
    async (string db, QuestionRequest req, HttpContext http, NlQueryService service,
        AskThrottle throttle, IOptions<LimitsOptions> limits, CancellationToken ct) =>
    {
        var scope = http.Scope();
        EnforceAskLimit(throttle, limits.Value, scope.ActorId);
        return Results.Ok(await service.AskAsync(scope.OwnerId, scope.ActorId, db, req.Question, ct));
    });

// Komandų juosta: komanda lietuviškai (įvesta ar pasakyta) -> modelis parenka komandą -> programa ją patikrina ir paruošia
dbs.MapPost("{db}/command",
    async (string db, CommandRequest req, HttpContext http, CommandService commands,
        AskThrottle throttle, IOptions<LimitsOptions> limits, CancellationToken ct) =>
    {
        var scope = http.Scope();
        EnforceAskLimit(throttle, limits.Value, scope.ActorId);
        return Results.Ok(await commands.RunAsync(scope.OwnerId, scope.ActorId, db, req, ct));
    });

// Ataskaita be modelio (pvz., kai vartotojas pats pakeičia diagramos nustatymus)
dbs.MapPost("{db}/report",
    (string db, ReportRequest req, HttpContext http, RecordService records) =>
    {
        var scope = http.Scope();
        var table = RecordService.FindTable(records.GetSchema(scope.OwnerId, db), req.Table);
        var spec = records.NormalizeReport(
            table.Columns, table.Name, req.GroupBy, req.DatePart, req.Metric, req.ValueColumn, req.Chart,
            req.Order, req.Limit, req.Filter, req.Title);
        return Results.Ok(records.RunReport(scope.OwnerId, db, spec));
    });

// Tiesiogiai vykdoma (redaguota) SELECT užklausa – tik skaitymo režimu
dbs.MapPost("{db}/run-sql", (string db, SqlRequest req, HttpContext http, QueryExecutor executor) =>
    Results.Ok(executor.RunReadOnly(http.Scope().OwnerId, db, req.Sql)));

// ---- Užklausos per visas vartotojo bazes (pradžios puslapis) ----
api.MapPost("ask",
    async (QuestionRequest req, HttpContext http, NlQueryService service,
        AskThrottle throttle, IOptions<LimitsOptions> limits, CancellationToken ct) =>
    {
        var scope = http.Scope();
        EnforceAskLimit(throttle, limits.Value, scope.ActorId);
        return Results.Ok(await service.AskAsync(scope.OwnerId, scope.ActorId, null, req.Question, ct));
    });

api.MapPost("run-sql", (SqlRequest req, HttpContext http, QueryExecutor executor) =>
    Results.Ok(executor.RunReadOnly(http.Scope().OwnerId, null, req.Sql)));

// Komanda pradžios puslapyje (kol nėra atidarytos bazės): tik sistemų kūrimas ir pagalba
api.MapPost("command",
    async (CommandRequest req, HttpContext http, CommandService commands,
        AskThrottle throttle, IOptions<LimitsOptions> limits, CancellationToken ct) =>
    {
        var scope = http.Scope();
        EnforceAskLimit(throttle, limits.Value, scope.ActorId);
        return Results.Ok(await commands.RunAsync(scope.OwnerId, scope.ActorId, null, req with { Table = null, Filter = null, Sort = null }, ct));
    });

// ---- Šablonai ir pagalba komandų juostai ----
api.MapGet("templates", () => Results.Ok(SystemTemplates.Describe()));
api.MapGet("help", () => Results.Ok(CommandService.HelpItems));

// ---- DI pasiūlytų duomenų pakeitimų patvirtinimas arba atšaukimas ----
// Patvirtinant siunčiamas tik pakeitimo numeris: vykdoma būtent ta užklausa, kurią vartotojas matė.
api.MapPost("changes/{id}/apply", (string id, HttpContext http, ChangeService changes) =>
    Results.Ok(changes.Apply(id, http.Scope().ActorId)));

api.MapDelete("changes/{id}", (string id, HttpContext http, ChangeService changes) =>
{
    changes.Cancel(id, http.Scope().ActorId);
    return Results.NoContent();
});

// ---- Mano klausimų istorija ----
api.MapGet("history", (string? db, int? limit, HttpContext http, QueryLogger log) =>
    Results.Ok(log.Query(http.Scope().ActorId, db, null, limit ?? 20)));

// =====================================================================
//  Administratorius
// =====================================================================
var admin = api.MapGroup("/admin").RequireAuthorization("Admin");

admin.MapGet("overview", (AdminService a) => Results.Ok(a.Overview()));

admin.MapGet("users", (string? q, AdminService a) => Results.Ok(a.Users(q)));

admin.MapGet("users/{id:long}", (long id, AdminService a) => Results.Ok(a.UserDetail(id)));

admin.MapPut("users/{id:long}", (long id, UpdateUserRequest req, HttpContext http, AdminService a) =>
    Results.Ok(a.UpdateUser(http.Scope().ActorId, id, req)));

admin.MapPost("users/{id:long}/password", (long id, SetPasswordRequest req, AdminService a) =>
{
    a.SetPassword(id, req.NewPassword);
    return Results.NoContent();
});

admin.MapDelete("users/{id:long}", (long id, HttpContext http, AdminService a) =>
    Results.Ok(new { deletedDatabases = a.DeleteUser(http.Scope().ActorId, id) }));

admin.MapGet("databases", (AdminService a) => Results.Ok(a.Databases()));

admin.MapGet("queries", (long? userId, string? status, int? limit, AdminService a) =>
    Results.Ok(a.Queries(userId, status, limit ?? 100)));

app.Run();
