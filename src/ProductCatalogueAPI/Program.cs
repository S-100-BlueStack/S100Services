using Microsoft.Extensions.Options;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Asp.Versioning;
using ProductCatalogueAPI.Services.Artifacts;
using ProductCatalogueAPI.Services.Scheduling;
using Microsoft.AspNetCore.Authentication.Negotiate;
using ProductCatalogueAPI.Filters;
using ProductCatalogueAPI.Hosting;
using ProductCatalogueAPI.OpenApi;
using S100FC.S128;
using Serilog.Events;
using Serilog;
using ProductCatalogue.Shared.Logging;

namespace ProductCatalogueAPI
{
    /// <summary>Hosts the ProductCatalogue HTTP API.</summary>
    public class Program
    {
        private const string outputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff}| [{Level:u3}] [{MachineName}] [{SourceContext}] {Message:lj} {NewLine}{Exception}";

        /// <summary>Starts the HTTP API with Windows authentication.</summary>
        /// <param name="args">Command-line configuration forwarded to the selected host.</param>
        [STAThread]
        public static async Task Main(string[] args) {
            // IIS and Windows Services may run without an interactive console.
            if (OperatingSystem.IsWindows() && Environment.UserInteractive) {
                try { Console.Title = "ProductCatalogue API"; }
                catch (IOException) { }
                catch (PlatformNotSupportedException) { }
            }
            var central_logpath = Environment.GetEnvironmentVariable("log_path");
            var builder = CreateApplicationBuilder(args);
            // Resolve Development from the actual host, rather than a separate environment-variable check.
            var bootstrap = new LoggerConfiguration()
                .Enrich.WithProperty("SourceContext", "ProductCatalogue")
                .MinimumLevel.Information()
                .WriteTo.Console()
                .WriteTo.File(
                    path: "logs/bootstrap.log",    // Log in project root
                    rollingInterval: RollingInterval.Infinite,
                    retainedFileCountLimit: 1,
                    shared: true);
            Log.Logger = DeveloperLog.Configure(bootstrap, builder.Environment.IsDevelopment(), "API").CreateBootstrapLogger();
            try {
                Log.Information("Bootstrap logger started");
                if (builder.Environment.IsDevelopment())
                    Log.Information("Shared development log enabled. RollingPath: {RollingPath}.", DeveloperLog.GetPath());
                await RunAsync(builder, central_logpath);
            }
            catch (Exception exception) {
                // Avoid exposing connection configuration embedded in startup exception messages.
                Log.Fatal("ProductCatalogue API terminated. FailureType: {FailureType}. StackTrace: {StackTrace}.", exception.GetType().Name, exception.StackTrace);
                throw;
            }
            finally {
                await Log.CloseAndFlushAsync();
            }
        }

        /// <summary>Configures the full host and replaces bootstrap logging with the runtime logger.</summary>
        /// <param name="builder">The configured API host builder.</param>
        /// <param name="central_logpath">Existing optional central log directory.</param>
        /// <returns>A task that completes when the API host stops.</returns>
        private static async Task RunAsync(WebApplicationBuilder builder, string? central_logpath) {
            // logging
            builder.Host.UseSerilog((context, loggerConfiguration) => {
                loggerConfiguration.MinimumLevel.Information()
                    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                    .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Warning)
                    .Enrich.FromLogContext()
                    .Enrich.WithProperty("MachineName", Environment.MachineName)
                    .Enrich.WithProperty("SourceContext", "ProductCatalogue")
                    .WriteTo.Console(outputTemplate: outputTemplate, restrictedToMinimumLevel: LogEventLevel.Verbose)
                    .WriteTo.File(
                        path: "Logs/ProductManagerAPI.log",
                        rollingInterval: RollingInterval.Infinite,
                        retainedFileCountLimit: 1,
                        shared: true,
                        outputTemplate: outputTemplate);
                DeveloperLog.Configure(loggerConfiguration, context.HostingEnvironment.IsDevelopment(), "API");
                if (!string.IsNullOrWhiteSpace(central_logpath)) {
                    if (!Path.Exists(central_logpath))
                        Log.Warning("The specified log_path '{log_path}' does not exist or the system cannot access the folder.", central_logpath);

                    var centralLogPath = Path.Combine(central_logpath, "productmanager.dev", "Logging", $"{Environment.MachineName}", "ProductManagerAPI.log");
                    loggerConfiguration.WriteTo.File(
                        path: centralLogPath,
                        rollingInterval: RollingInterval.Day,
                        retainedFileCountLimit: 365,
                        shared: true,
                        outputTemplate: outputTemplate);
                }
                else {
                    Log.Warning("No central log path configured. Set environment variable 'log_path' to enable logging to a central location.");
                }
            });
            // Add services to the container.
            builder.Services.AddScoped<MutationAuditLogFilter>();
            builder.Services.AddControllers(options => options.Filters.AddService<MutationAuditLogFilter>())
             .AddJsonOptions(options => {
                 var o = options.JsonSerializerOptions;

                 o.WriteIndented = false;
                 o.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
                 o.PropertyNameCaseInsensitive = true;
                 o.PropertyNamingPolicy = null;
                 o.AppendTypeInfoResolver();
             });
            builder.Services.AddEndpointsApiExplorer();

            builder.Services.AddSwaggerGen(options => {
                // Include XML comments if generated
                var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
                var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
                if (File.Exists(xmlPath))
                    options.IncludeXmlComments(xmlPath);
                var contractXml = Path.Combine(AppContext.BaseDirectory, "ProductCatalogue.Contracts.xml");
                if (File.Exists(contractXml))
                    options.IncludeXmlComments(contractXml);
                options.OperationFilter<SwaggerAllowedValuesOperationFilter>();
            });
#if DEBUG
            builder.Services.AddCors(options => {
                options.AddPolicy("AllowFrontend",
                    policy => {
                        policy.WithOrigins(["http://localhost:5173", "https://localhost:5173", "https://localhost:5174"])
                              .AllowAnyHeader()
                              .AllowCredentials()
                              .AllowAnyMethod();
                    });
            });
#endif
            // API authentication is separate from the background Worker's service identity.
            ConfigureWindowsSso(builder.Services, builder.Configuration);
            // Preserve the legacy versioning error envelope for existing API clients.
            builder.Services.AddErrorObjects();
            builder.Services.AddApiVersioning(options => {
                options.AssumeDefaultVersionWhenUnspecified = true;
                options.DefaultApiVersion = new ApiVersion(1, 0);
                options.ReportApiVersions = true;
                options.ApiVersionReader = new QueryStringApiVersionReader();
            }).AddMvc();

            builder.Services.AddRouting(options => {
                options.LowercaseUrls = true;
            });

            builder.Services.AddOptions<ScheduledJobOptions>()
                .Bind(builder.Configuration.GetSection(ScheduledJobOptions.SectionName))
                .Validate(options => options.LeaseSeconds is >= 30 and <= 1800 && options.MaxAttempts is >= 1 and <= 10
                    && options.RetryLimitSeconds is >= 5 and <= 3600, "Invalid ScheduledJobs configuration.")
                .ValidateOnStart();
            builder.Services.AddScoped<ScheduledJobRepository>();
            builder.Services.AddHostedService<JobLeaseRecovery>();
            builder.Services.AddHostedService<CatalogueReconciliation>();
            builder.Services.AddScoped<EncCatalogueVersionFence>();
            builder.Services.AddScoped<ProductArtifactQuery>();

            // Problem details & Exception handling
            builder.Services.AddProblemDetails();
            builder.Services.AddExceptionHandler<CustomExceptionHandler>();


            // Configure ArcGIS and ProductCatalogue services
            await builder.Services.AddS100ProductCatalogue(builder.Configuration);
            builder.Services.AddProductCatalogueBackend(builder.Configuration);
            var app = builder.Build();

            // Development request timings are needed for the polling, verification and receipt routes too.
            if (app.Environment.IsDevelopment())
                app.UseSerilogRequestLogging(options => options.GetLevel = RequestLoggingPolicy.GetLevel);
            app.UseExceptionHandler();
            // Configure the HTTP request pipeline.
            app.UseHttpsRedirection();
            app.UseRouting();
#if DEBUG
            app.UseCors("AllowFrontend");
#endif

            app.UseAuthentication();
            app.UseAuthorization();

            // Middleware endpoints must run after SSO; Swagger uses the access fallback.
            app.UseSwagger();
            app.UseSwaggerUI(e => e.RoutePrefix = "swagger");
            app.MapControllers();
            app.Use(async (context, next) => {
                if (context.Request.Path == "/") {
                    context.Response.Redirect("/api/swagger");
                    return;
                }
                await next();
            });
            await app.RunAsync();
        }

        /// <summary>Restores Negotiate SSO and the configured SID-based API policies.</summary>
        /// <param name="services">The API host's services; the background Worker does not register HTTP authentication.</param>
        /// <param name="configuration">Contains the existing Policies path to the external SID policy JSON file.</param>
        /// <exception cref="InvalidOperationException">The policy path or any required policy is missing, empty or unknown.</exception>
        /// <exception cref="IOException">The configured policy file cannot be read.</exception>
        /// <exception cref="JsonException">The configured policy file is not a valid policy dictionary.</exception>
        internal static void ConfigureWindowsSso(IServiceCollection services, IConfiguration configuration) {
            var path = configuration["Policies"];
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("Configure 'Policies' with the path to the Windows SID authorization policy JSON file.");

            var json = File.ReadAllText(path);
            var groupPolicies = JsonSerializer.Deserialize<Dictionary<string, string[]>>(json, new JsonSerializerOptions {
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            }) ?? throw new InvalidOperationException("The Windows SID authorization policy file must contain a policy dictionary.");
            string[] requiredPolicies = ["productmanager:access", "productmanager:manage", "productmanager:distribute"];
            foreach (var policyName in requiredPolicies) {
                if (!groupPolicies.TryGetValue(policyName, out var sids) || sids is null || sids.Length == 0 || sids.Any(string.IsNullOrWhiteSpace))
                    throw new InvalidOperationException($"Authorization policy '{policyName}' must contain at least one non-empty SID.");
            }
            const string executePolicy = "productmanager:execute";
            foreach (var policyName in groupPolicies.Keys) {
                if (policyName != executePolicy && !requiredPolicies.Contains(policyName, StringComparer.Ordinal))
                    throw new InvalidOperationException($"Unknown authorization policy: {policyName}");
            }

            var executionSids = groupPolicies.GetValueOrDefault(executePolicy) ?? [];
            if (groupPolicies.ContainsKey(executePolicy) &&
                (executionSids.Length == 0 || executionSids.Any(string.IsNullOrWhiteSpace)))
                throw new InvalidOperationException($"Authorization policy '{executePolicy}' must contain at least one non-empty SID.");

            services.AddHttpContextAccessor();
            services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
            services.AddAuthorization(options => {
                foreach (var policy in groupPolicies) {
                    if (policy.Key == executePolicy)
                        continue;
                    options.AddPolicy(policy.Key, p => {
                        p.RequireAuthenticatedUser();
                        if (policy.Key == "productmanager:distribute") {
                            p.RequireAssertion(context => {
                                var identities = context.User.Identities.Where(identity => identity.IsAuthenticated)
                                    .SelectMany(identity => identity.FindAll(ClaimTypes.PrimarySid)).Take(2).ToArray();
                                return identities.Length == 1 && context.User.FindFirstValue(ClaimTypes.PrimarySid) == identities[0].Value
                                    && policy.Value.Contains(identities[0].Value, StringComparer.Ordinal);
                            });
                        }
                        else p.RequireClaim(ClaimTypes.GroupSid, policy.Value);
                    });
                }
                options.AddPolicy(executePolicy, p => {
                    p.RequireAuthenticatedUser();
                    p.RequireAssertion(context => {
                        var identities = context.User.Identities.Where(identity => identity.IsAuthenticated)
                            .SelectMany(identity => identity.FindAll(ClaimTypes.PrimarySid)).Take(2).ToArray();
                        return identities.Length == 1
                            && context.User.FindFirstValue(ClaimTypes.PrimarySid) == identities[0].Value
                            && executionSids.Contains(identities[0].Value, StringComparer.Ordinal);
                    });
                });
                // Unannotated routes still require the baseline application access policy.
                options.FallbackPolicy = options.GetPolicy("productmanager:access");
            });
            Log.Information("Windows SSO authorization policies configured");
        }

        internal static WebApplicationBuilder CreateApplicationBuilder(
            string[] args,
            string? contentRootPath = null
        ) => WebApplication.CreateBuilder(new WebApplicationOptions {
            Args = args,
            ContentRootPath = contentRootPath
        });
    }
}
