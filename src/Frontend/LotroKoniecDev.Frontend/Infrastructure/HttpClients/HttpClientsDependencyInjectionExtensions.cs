using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using LotroKoniecDev.AuthSystem.Contracts.Common;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.AuthSystemHttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Settings;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Timeout;

namespace LotroKoniecDev.Frontend.Infrastructure.HttpClients;

public static class HttpClientsDependencyInjectionExtensions
{
    internal const int CircuitBreakerMinimumThroughput = 10;

    /// <summary>Per attempt, for ordinary JSON calls.</summary>
    internal static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Per attempt, for a multipart upload. It covers sending exported.txt (about 80 MB) or the catalog zip (up
    /// to 110 MB) plus the API's import, which takes minutes for the first one (spec 0003). A copy into
    /// identical rows gets it too (#1587).
    /// </summary>
    internal static readonly TimeSpan UploadRequestTimeout = TimeSpan.FromMinutes(5);

    extension(IServiceCollection services)
    {
        /// <summary>
        /// Every factory client starts on <see cref="CreatePrimaryHandler"/>, and one given its own standard
        /// transport still follows no redirect and keeps no cookie. So a new client is safe even when nobody
        /// remembers the setting (#922). It also reaches the OTLP exporter's clients, which need neither.
        /// </summary>
        public IServiceCollection AddHttpClientDefaults()
        {
            services.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(CreatePrimaryHandler));

            // A post-configure also reaches a transport set by a client's own ConfigurePrimaryHttpMessageHandler.
            services.PostConfigureAll<HttpClientFactoryOptions>(options =>
                options.HttpMessageHandlerBuilderActions.Add(builder => SwitchOffRedirectsAndCookies(builder.PrimaryHandler)));

            return services;
        }

        public IServiceCollection AddHttpClients()
        {
            services.AddTransient<TranslationContentNegotiationAndAuthDelegatingHandler>();

            services.AddHttpClient<ITranslationSystemClient, TranslationSystemClient>((sp, client) =>
                {
                    TranslationSystemSettings settings = sp
                        .GetRequiredService<IOptions<TranslationSystemSettings>>().Value;
                    client.BaseAddress = new Uri(settings.BaseUrl);

                    // The resilience pipeline owns the time limit. The default 100-second HttpClient.Timeout
                    // would cut a large upload short.
                    client.Timeout = Timeout.InfiniteTimeSpan;
                })
                .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
                .AddSameOriginHandler<TranslationSystemSettings>(settings => settings.BaseUrl)
                .AddJsonBodyLimitHandler(TranslationSystemApiLimits.MaxRequestBodyBytes)
                .AddHttpMessageHandler<TranslationContentNegotiationAndAuthDelegatingHandler>()
                // Outside the resilience handler, so a retry never adds the caller headers twice (ADR-0054).
                .AddFrontendCallerHandler<TranslationSystemSettings>(settings => settings.CallerKey)
                .AddResiliencePerEndpoint("TranslationSystemResilience");

            services.AddTransient<AuthContentNegotiationAndAuthDelegatingHandler>();
            services.AddHttpContextAccessor();

            services.AddHttpClient<IAuthSystemClient, AuthSystemClient>((sp, client) =>
                {
                    AuthSystemSettings settings = sp
                        .GetRequiredService<IOptions<AuthSystemSettings>>().Value;
                    client.BaseAddress = new Uri(settings.BaseUrl);
                    client.Timeout = Timeout.InfiniteTimeSpan;
                })
                .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
                .AddSameOriginHandler<AuthSystemSettings>(settings => settings.BaseUrl)
                .AddJsonBodyLimitHandler(AuthSystemApiLimits.MaxRequestBodyBytes)
                .AddHttpMessageHandler<AuthContentNegotiationAndAuthDelegatingHandler>()
                // Outside the resilience handler, so a retry never adds the caller headers twice (ADR-0054).
                .AddFrontendCallerHandler<AuthSystemSettings>(settings => settings.CallerKey)
                .AddResiliencePerEndpoint("AuthSystemResilience");

            return services;
        }
    }

    extension(IHttpClientBuilder builder)
    {
        /// <summary>It must be the first handler (#830).</summary>
        internal IHttpClientBuilder AddSameOriginHandler<TSettings>(Func<TSettings, string> readBaseUrl)
            where TSettings : class =>
            builder.AddHttpMessageHandler(serviceProvider => new SameOriginDelegatingHandler(
                new Uri(readBaseUrl(serviceProvider.GetRequiredService<IOptions<TSettings>>().Value)),
                serviceProvider.GetRequiredService<ILogger<SameOriginDelegatingHandler>>()));

        /// <summary>Outside the resilience handler, so the answer is the same while an endpoint is paused (#1549).</summary>
        internal IHttpClientBuilder AddJsonBodyLimitHandler(long maxBodyBytes) =>
            builder.AddHttpMessageHandler(serviceProvider => new JsonBodyLimitDelegatingHandler(
                maxBodyBytes,
                serviceProvider.GetRequiredService<ILogger<JsonBodyLimitDelegatingHandler>>()));

        /// <summary>One box has one key today, but each API's settings carry their own copy (ADR-0054).</summary>
        internal IHttpClientBuilder AddFrontendCallerHandler<TSettings>(Func<TSettings, string?> readCallerKey)
            where TSettings : class =>
            builder.AddHttpMessageHandler(serviceProvider => new FrontendCallerDelegatingHandler(
                serviceProvider.GetRequiredService<IHttpContextAccessor>(),
                readCallerKey(serviceProvider.GetRequiredService<IOptions<TSettings>>().Value)));

        /// <summary>
        /// Each endpoint has its own circuit breaker, so one that does not answer stops no other call (#1549).
        /// </summary>
        internal IHttpClientBuilder AddResiliencePerEndpoint(string pipelineName)
        {
            builder.AddResilienceHandler(pipelineName, ConfigureResiliencePipeline)
                .SelectPipelineBy(_ => EndpointOf);

            return builder;
        }
    }

    /// <summary>
    /// No redirects: .NET drops <c>Authorization</c> on a redirect but sends every other header again, the
    /// caller key too, and a <c>307</c>/<c>308</c> sends the form body again (#830, #899). No cookies: one
    /// handler serves every visitor, so a kept cookie would go out with other visitors' calls (#924). The TMS
    /// and auth typed clients never replace their handler, so connections are renewed every 15 minutes for DNS.
    /// </summary>
    internal static SocketsHttpHandler CreatePrimaryHandler() => new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(15),
        AllowAutoRedirect = false,
        UseCookies = false
    };

    /// <summary>
    /// Acts on the standard transport at the end of the chain, for the reasons on
    /// <see cref="CreatePrimaryHandler"/>. Any other transport, such as a test's stand-in, is left alone.
    /// </summary>
    internal static void SwitchOffRedirectsAndCookies(HttpMessageHandler handler)
    {
        HttpMessageHandler? transport = handler;
        while (transport is DelegatingHandler delegatingHandler)
        {
            transport = delegatingHandler.InnerHandler;
        }

        switch (transport)
        {
            case SocketsHttpHandler socketsHandler:
                socketsHandler.AllowAutoRedirect = false;
                socketsHandler.UseCookies = false;
                break;
            case HttpClientHandler clientHandler:
                clientHandler.AllowAutoRedirect = false;
                clientHandler.UseCookies = false;
                break;
        }
    }

    /// <summary>
    /// A copy into identical rows can write the largest group on prod, about 14,000 rows, in one request
    /// (#1587, spec 0019).
    /// </summary>
    internal static TimeSpan ResolveTimeout(HttpRequestMessage? request) =>
        request?.Content switch
        {
            MultipartFormDataContent => UploadRequestTimeout,
            JsonContent { ObjectType: { } bodyType } when bodyType == typeof(FillIdenticalTranslationsRequest) => UploadRequestTimeout,
            _ => DefaultRequestTimeout
        };

    /// <summary>
    /// A multipart upload's body can be read only once, and an upload refused as too large will not pass
    /// on a second try. A password confirmation spends one permit of the account's budget per attempt
    /// (ADR-0053), and a timed-out attempt may still be served, so one click would spend several. A copy
    /// into identical rows spends one save permit per row it writes, and a retry after a fill that landed
    /// would report that it wrote nothing (ADR-0072 amendment of 2026-11-27). The circuit breaker uses the same
    /// answer, so these failures never count toward opening it.
    /// </summary>
    internal static bool MayRetry(HttpRequestMessage? request) =>
        request?.Content switch
        {
            MultipartFormDataContent => false,
            JsonContent { ObjectType: { } bodyType } when bodyType.IsAssignableTo(typeof(IPasswordConfirmationRequest)) => false,
            JsonContent { ObjectType: { } bodyType } when bodyType == typeof(FillIdenticalTranslationsRequest) => false,
            _ => true
        };

    /// <summary>
    /// Names the circuit breaker of a call (#1549), and the call in a log line. Every id is masked, or each row would get a breaker of its
    /// own. The name goes into the logs, so it holds no value from the query. The word before a number is a part of
    /// the id: a catalog entry is named by its kind and its DID (ADR-0086), and the kind is text from the reader's
    /// address, so unmasked it would give everyone a way to add breakers without an end.
    /// </summary>
    internal static string EndpointOf(HttpRequestMessage request)
    {
        Uri address = request.RequestUri!;
        string[] segments = address.AbsolutePath.Split('/');
        string path = string.Join('/', segments.Select((segment, index) =>
            IsId(segment) || IsNumber(segments.ElementAtOrDefault(index + 1)) ? "{id}" : segment));
        string endpoint = $"{request.Method} {path}";

        // The next-row read asks the list's address for something else (ADR-0077), so it can fail alone. Another
        // optional read that does this to a main call's address needs a line here; the same request needs none,
        // because both fail together.
        return QueryHelpers.ParseQuery(address.Query).ContainsKey(nameof(ListTranslationsRequest.After))
            ? $"{endpoint}?{nameof(ListTranslationsRequest.After)}"
            : endpoint;
    }

    /// <summary>
    /// An id in an address is a GUID, or a number, as in spec 0008. One of another shape needs a case here.
    /// </summary>
    private static bool IsId(string segment) => Guid.TryParse(segment, out _) || IsNumber(segment);

    /// <summary>With a sign too: a reader's address can hold a negative number, and it reaches the API as it is.</summary>
    private static bool IsNumber(string? segment) =>
        long.TryParse(segment, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);

    private static void ConfigureResiliencePipeline(ResiliencePipelineBuilder<HttpResponseMessage> pipeline)
    {
        pipeline.AddRetry(new HttpRetryStrategyOptions
        {
            MaxRetryAttempts = 2,
            Delay = TimeSpan.FromMilliseconds(500),
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            ShouldHandle = args => ValueTask.FromResult(IsHandledTransientFailure(args.Outcome, args.Context))
        });

        pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
        {
            SamplingDuration = TimeSpan.FromSeconds(30),
            FailureRatio = 0.5,
            MinimumThroughput = CircuitBreakerMinimumThroughput,
            BreakDuration = TimeSpan.FromSeconds(30),
            ShouldHandle = args => ValueTask.FromResult(EndpointDidNotAnswer(args.Outcome, args.Context))
        });

        pipeline.AddTimeout(new TimeoutStrategyOptions
        {
            TimeoutGenerator = args => ValueTask.FromResult(ResolveTimeout(args.Context.GetRequestMessage()))
        });
    }

    private static bool IsHandledTransientFailure(Outcome<HttpResponseMessage> outcome, ResilienceContext context)
    {
        if (!MayRetry(context.GetRequestMessage()))
        {
            return false;
        }

        return outcome.Result?.StatusCode >= HttpStatusCode.InternalServerError
               || outcome.Exception is not null;
    }

    /// <summary>
    /// What the circuit breaker takes for a failure (#1549). Every other outcome counts as an answer: a plain 500
    /// too, because one row can cause it while the endpoint works for the rest, and a call its own page cancelled.
    /// </summary>
    private static bool EndpointDidNotAnswer(Outcome<HttpResponseMessage> outcome, ResilienceContext context)
    {
        if (!MayRetry(context.GetRequestMessage()))
        {
            return false;
        }

        return outcome.Exception is HttpRequestException or TimeoutRejectedException
               || outcome.Result?.StatusCode is HttpStatusCode.BadGateway
                   or HttpStatusCode.ServiceUnavailable
                   or HttpStatusCode.GatewayTimeout;
    }
}
