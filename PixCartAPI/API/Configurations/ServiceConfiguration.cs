using System.Reflection;
using API.Middleware;
using API.Service;
using BAL.Interface;
using DAL.Helpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.OpenApi;
using Model;
using Utils;
using Utils.Interface;

namespace API.Configurations;

/// <summary>
/// Everything the API registers: settings, Utils helpers, every DAL and BAL class (found by name, so a new module needs
/// no change here), background workers, JSON in the reference API's format, CORS, Swagger.
/// </summary>
public static class ServiceConfiguration
{
    public static AppSettings AddPixCart(this WebApplicationBuilder builder)
    {
        var settings = builder.Configuration.GetSection("App").Get<AppSettings>() ?? new AppSettings();
        var services = builder.Services;
        services.AddSingleton(settings);
        services.AddHttpContextAccessor();
        services.AddHttpClient();
        services.AddMemoryCache();

        // Utils (company helpers)
        services.AddSingleton<IMySqlDapperHelper, MySqlDapperHelper>();
        services.AddSingleton<API.Infrastructure.RefundQueue>();
        services.AddSingleton<BAL.Interface.IRefundQueue>(sp => sp.GetRequiredService<API.Infrastructure.RefundQueue>());
        services.AddHostedService<API.Infrastructure.RefundWorker>();
        // scheduled jobs worker (reference: jobs.py); same RunJobs gate as the BAL hosted-service scan
        if (settings.RunJobs && !settings.IsTest)
            services.AddHostedService<API.Infrastructure.JobsWorker>();
        services.AddSingleton<IMySqlHelper, Utils.MySqlHelper>();
        services.AddSingleton<IMailHelper, MailHelper>();
        services.AddSingleton<ISMSHelper, SMSHelper>();
        services.AddSingleton<IFTPHelpers, FTPHelpers>();
        services.AddSingleton<IImageUpload, ImageUpload>();
        services.AddSingleton<EncryptDecrypt>();
        services.AddSingleton<DatabaseMigrator>();
        services.AddSingleton<DAL.SearchDocumentCache>(); // storefront search documents, shared by all requests
        services.AddSingleton<TokenService>();
        services.AddScoped<ICurrentUser, CurrentUserService>();
        Automapper.Configure();

        // every *DAL class (scoped), and every *BAL class under its I*BAL interface when it has one
        RegisterByName(services, typeof(DAL.SettingsDAL).Assembly, "DAL");
        RegisterByName(services, typeof(BAL.AccessBAL).Assembly, "BAL");
        // The storefront's optional deal-timer hook is the same DealsBAL instance as IDealsBAL.
        services.AddScoped<BAL.Interface.IDealSync>(sp => sp.GetRequiredService<BAL.DealsBAL>());
        // Webhooks: RazorpayX payout events move payouts, courier tracking moves packages.
        services.AddScoped<BAL.IPayoutWebhookTarget, BAL.PayoutWebhookTarget>();
        services.AddScoped<BAL.IShipmentWebhookTarget, BAL.ShipmentWebhookTarget>();
        // Sponsored products in the storefront search, from the advertising module.
        services.AddScoped<BAL.Interface.ISponsoredProducts, BAL.SponsoredProducts>();
        // AI for the storefront and translations: whether a model is connected for a route, and the translation engine.
        services.AddScoped<BAL.Interface.IAiAvailability, BAL.AI.AiAvailability>();
        services.AddScoped<BAL.Interface.ITranslationEngine, BAL.AI.AiTranslationEngine>();
        services.AddScoped<IRazorpayClient, BAL.RazorpayClient>(); // customers and saved-card tokens (payments may replace it)

        // background workers (BAL/BackgroundWorkerService): scheduled jobs, notifications, refunds ...
        if (settings.RunJobs && !settings.IsTest)
        {
            foreach (var t in typeof(BAL.AccessBAL).Assembly.GetTypes()
                         .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IHostedService).IsAssignableFrom(t)
                                     // EngagementAlertsWorker duplicates JobsWorker's "alerts" job (same two BAL calls, same 10-minute
                                     // cadence, no shared lock): both fired and shoppers got every back-in-stock and price-drop note twice.
                                     // JobsWorker (reference: jobs.py) owns the schedule; the class stays for reference.
                                     && t != typeof(BAL.BackgroundWorkerService.EngagementAlertsWorker)))
                services.AddSingleton(typeof(IHostedService), t);
        }

        services.AddControllers(o =>
            {
                o.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
                // the reference API's sign-in/permission rule per route, applied before the body is read
                o.Filters.Add<API.Infrastructure.RouteGuardFilter>();
                // times in answers as ISO 8601 with microseconds and the offset ("...56.101216+00:00")
                o.Filters.Add<API.Infrastructure.ApiJsonFilter>();
                // query strings checked against the reference rules, with its 422 answers (after sign-in, before the body)
                o.Filters.Add<API.Infrastructure.QueryRulesFilter>();
                // JSON bodies checked against the reference schemas, with its 422 answers and field order
                o.Filters.Add<API.Infrastructure.BodyRulesFilter>();
                // yes/no, on/off, 1/0 ... for bool parameters, ahead of the default binder that knows only true/false
                var simple = o.ModelBinderProviders.OfType<Microsoft.AspNetCore.Mvc.ModelBinding.Binders.SimpleTypeModelBinderProvider>().First();
                o.ModelBinderProviders.Insert(o.ModelBinderProviders.IndexOf(simple), new API.Infrastructure.FormBoolBinderProvider());
            })
            .AddJsonOptions(o =>
            {
                var j = JsonHelper.Options;
                o.JsonSerializerOptions.PropertyNamingPolicy = j.PropertyNamingPolicy;
                o.JsonSerializerOptions.DictionaryKeyPolicy = j.DictionaryKeyPolicy;
                o.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
                o.JsonSerializerOptions.Converters.Add(new API.Infrastructure.IsoDateTimeConverter());
                o.JsonSerializerOptions.Encoder = j.Encoder;
            })
            .ConfigureApiBehaviorOptions(o =>
            {
                o.InvalidModelStateResponseFactory = ValidationResponse;
                // An IFormFile parameter would otherwise add a hidden "multipart only" rule that answers 415 before
                // any filter runs, so a visitor got 415 where the reference says 401 (sign-in is checked first there).
                o.SuppressConsumesConstraintForFormFileParameters = true;
            });

        services.AddCors(o => o.AddDefaultPolicy(p => p
            .WithOrigins(settings.CorsOriginList.ToArray())
            .AllowCredentials()
            .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
            .WithHeaders("Authorization", "Content-Type", "X-Requested-With", "X-Request-ID", "X-Chat-Key")));

        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(o =>
        {
            o.SwaggerDoc("v1", new OpenApiInfo { Title = $"{settings.AppName} Marketplace API", Version = "1.0" });
            o.CustomSchemaIds(t => t.FullName?.Replace('+', '.'));
        });
        return settings;
    }

    private static void RegisterByName(IServiceCollection services, Assembly asm, string suffix)
    {
        foreach (var t in asm.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false, IsGenericType: false } && t.Name.EndsWith(suffix)))
        {
            var iface = t.GetInterfaces().FirstOrDefault(i => i.Name == "I" + t.Name);
            if (iface != null) services.AddScoped(iface, t);
            services.AddScoped(t);
        }
    }

    // ---------------------------------------------------------------- validation errors in plain words

    private static readonly Dictionary<string, string> FieldLabels = new()
    {
        ["hsn_code"] = "HSN code", ["gst_bps"] = "GST rate", ["gstin"] = "GSTIN", ["pan"] = "PAN", ["ifsc"] = "IFSC", ["upi"] = "UPI ID", ["sku"] = "SKU",
        ["mrp_paise"] = "MRP", ["price_paise"] = "Selling price", ["qty"] = "Quantity", ["pincode"] = "PIN code", ["phone"] = "Mobile number",
        ["email"] = "Email", ["otp"] = "Code", ["code"] = "Code", ["line1"] = "Address", ["state_code"] = "State", ["vehicle_no"] = "Vehicle number",
    };

    private static IActionResult ValidationResponse(ActionContext ctx)
    {
        var fields = new Dictionary<string, string>();
        foreach (var (key, entry) in ctx.ModelState)
        {
            if (entry.Errors.Count == 0) continue;
            var name = ToSnake(key.Replace("$.", "").Replace("body.", ""));
            var msg = entry.Errors[0].ErrorMessage;
            if (string.IsNullOrWhiteSpace(msg)) msg = "is not valid";
            fields[string.IsNullOrEmpty(name) ? "_" : name] = msg;
        }
        var first = fields.FirstOrDefault();
        var last = first.Key?.Split('.').LastOrDefault(p => !p.All(char.IsDigit)) ?? "";
        var label = FieldLabels.TryGetValue(last, out var l) ? l : (last.Replace('_', ' ').Trim() is { Length: > 0 } s ? char.ToUpper(s[0]) + s[1..] : "Input");
        var message = first.Key is null or "_" ? (first.Value ?? "Invalid input") : $"{label}: {first.Value}";
        return new ObjectResult(new { error = new { code = "validation_error", message, fields } }) { StatusCode = 422 };
    }

    private static string ToSnake(string s) =>
        string.Concat(s.Select((c, i) => char.IsUpper(c) ? (i > 0 && s[i - 1] != '.' ? "_" : "") + char.ToLowerInvariant(c) : c.ToString()));

    // ---------------------------------------------------------------- pipeline

    public static async Task UsePixCartAsync(this WebApplication app, AppSettings settings)
    {
        settings.ValidateForProduction(); // never run production on the development secrets
        if (!settings.IsTest) await app.Services.GetRequiredService<DatabaseMigrator>().MigrateAsync();
        app.UseMiddleware<RequestContextMiddleware>();
        app.UseMiddleware<ExceptionMiddleware>();
        app.UseMiddleware<UnmatchedRouteMiddleware>(); // 404/405 {"detail": ...} for API and media paths no route serves
        if (!settings.IsProduction)
        {
            app.UseSwagger(o => o.RouteTemplate = "api/docs/{documentName}/swagger.json");
            app.UseSwaggerUI(o => { o.RoutePrefix = "api/docs"; o.SwaggerEndpoint("/api/docs/v1/swagger.json", "PixCart API"); });
        }
        // public images (local storage); product photos are immutable (new uploads get new names)
        var media = Path.GetFullPath(settings.MediaRoot);
        Directory.CreateDirectory(media);
        SeedDemoMedia(media, app.Environment.ContentRootPath, app.Logger);
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(media),
            RequestPath = settings.MediaBaseUrl,
            OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable",
        });
        app.UseCors();
        app.MapControllers();

        // Windows hosting (one IIS site): the built Angular app is published into wwwroot and served from here, so the
        // site and the API share one address (same-origin cookies, no proxy). A page path (GET or HEAD, no endpoint, no
        // file extension, not an API or media path) gets index.html and Angular's router shows the page. This is a
        // middleware, not a fallback route: a fallback route would also be a candidate for API paths and turn a wrong
        // method (405) into a 404 (API and media paths: UnmatchedRouteMiddleware).
        var web = Path.Combine(app.Environment.ContentRootPath, "wwwroot");
        if (File.Exists(Path.Combine(web, "index.html")))
        {
            app.UseStaticFiles(new StaticFileOptions
            {
                OnPrepareResponse = c =>
                {
                    var name = c.File.Name;
                    // hashed bundles never change; index.html must always be fresh after a deploy
                    c.Context.Response.Headers.CacheControl = name == "index.html" ? "no-cache" :
                        System.Text.RegularExpressions.Regex.IsMatch(name, @"-[A-Z0-9]{8}\.(js|css)$") ? "public, max-age=31536000, immutable" : "public, max-age=3600";
                },
            });
        }

        if (settings.StorageBackend == "ftp" && !string.IsNullOrWhiteSpace(settings.FtpHost))
            UseFtpMediaFallback(app, settings);

        if (File.Exists(Path.Combine(web, "index.html")))
        {
            var index = Path.Combine(web, "index.html");
            app.Use(async (ctx, next) =>
            {
                var path = ctx.Request.Path;
                var page = ctx.GetEndpoint() is null && (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method))
                           && !Path.HasExtension(path.Value) && !path.StartsWithSegments("/api") && !path.StartsWithSegments(settings.MediaBaseUrl);
                if (!page)
                {
                    await next(ctx);
                    return;
                }
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.Headers.CacheControl = "no-cache";
                await ctx.Response.SendFileAsync(index);
            });
        }
    }

    private static void UseFtpMediaFallback(WebApplication app, AppSettings settings)
    {
        var contentTypes = new FileExtensionContentTypeProvider();
        contentTypes.Mappings[".apk"] = "application/vnd.android.package-archive";
        var mediaPrefix = settings.MediaBaseUrl;
        var ftp = app.Services.GetRequiredService<IFTPHelpers>();

        app.Use(async (ctx, next) =>
        {
            if (ctx.GetEndpoint() is not null ||
                (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)) ||
                !ctx.Request.Path.StartsWithSegments(mediaPrefix, out var remainder))
            {
                await next(ctx);
                return;
            }

            var key = remainder.Value?.TrimStart('/') ?? "";
            if (key.Length == 0 || key.Contains(".."))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            try
            {
                var bytes = await ftp.DownloadAsync($"media/{key}", ctx.RequestAborted);
                ctx.Response.ContentType = contentTypes.TryGetContentType(key, out var mime) ? mime : "application/octet-stream";
                ctx.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                ctx.Response.ContentLength = bytes.Length;
                if (!HttpMethods.IsHead(ctx.Request.Method))
                    await ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted);
            }
            catch (NotFoundException)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            }
        });
    }

    private static void SeedDemoMedia(string mediaRoot, string contentRoot, ILogger log)
    {
        var productsDir = Path.Combine(mediaRoot, "products");
        if (Directory.Exists(productsDir) && Directory.EnumerateFiles(productsDir).Any()) return;
        var candidates = new[]
        {
            Path.Combine(contentRoot, "..", "db", "media"),
            Path.Combine(contentRoot, "..", "..", "db", "media"),
            Path.Combine(contentRoot, "db", "media"),
        };
        var seed = candidates.FirstOrDefault(Directory.Exists);
        if (seed is null) return;
        var copied = 0;
        foreach (var file in Directory.EnumerateFiles(seed, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(seed, file);
            var dest = Path.Combine(mediaRoot, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (!File.Exists(dest))
            {
                File.Copy(file, dest);
                copied++;
            }
        }
        if (copied > 0) log.LogInformation("Seeded {Count} demo media files from {Source}", copied, seed);
    }
}
