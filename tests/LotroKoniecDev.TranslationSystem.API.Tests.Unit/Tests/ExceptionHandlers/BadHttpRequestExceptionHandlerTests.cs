using System.Text.Json;
using LotroKoniecDev.TranslationSystem.API.ExceptionHandlers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.ExceptionHandlers;

/// <summary>
/// Pins that a too-large upload is a 413 however the framework raised it, and every other bad request
/// stays a 400 (#208).
/// </summary>
public sealed class BadHttpRequestExceptionHandlerTests
{
    [Fact]
    public async Task TryHandleAsync_ForKestrelRequestBodyTooLarge_ShouldReturn413()
    {
        BadHttpRequestException exception = new("Request body too large.", StatusCodes.Status413PayloadTooLarge);

        (bool handled, DefaultHttpContext context, ProblemDetails? problemDetails) = await HandleAsync(exception);

        handled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status413PayloadTooLarge);
        problemDetails.ShouldNotBeNull();
        problemDetails.Status.ShouldBe(StatusCodes.Status413PayloadTooLarge);
        problemDetails.Extensions["errorCode"].ShouldBe("Http.PayloadTooLarge");
    }

    [Fact]
    public async Task TryHandleAsync_ForMultipartLengthLimitWrappedAsBadRequest_ShouldReturn413()
    {
        // Minimal-API binding wraps the multipart limit's InvalidDataException in a 400.
        BadHttpRequestException exception = new(
            "Failed to read parameter \"file\" from the request body as form.",
            StatusCodes.Status400BadRequest,
            new InvalidDataException("Multipart body length limit 65536 exceeded."));

        (bool handled, DefaultHttpContext context, ProblemDetails? problemDetails) = await HandleAsync(exception);

        handled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status413PayloadTooLarge);
        problemDetails.ShouldNotBeNull();
        problemDetails.Extensions["errorCode"].ShouldBe("Http.PayloadTooLarge");
    }

    [Fact]
    public async Task TryHandleAsync_ForKestrel413WrappedDuringFormRead_ShouldReturn413()
    {
        // Kestrel's body cap hit during the form read, wrapped as a 400.
        BadHttpRequestException exception = new(
            "Failed to read parameter \"file\" from the request body as form.",
            StatusCodes.Status400BadRequest,
            new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge));

        (bool handled, DefaultHttpContext context, ProblemDetails? problemDetails) = await HandleAsync(exception);

        handled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status413PayloadTooLarge);
        problemDetails.ShouldNotBeNull();
        problemDetails.Extensions["errorCode"].ShouldBe("Http.PayloadTooLarge");
    }

    [Fact]
    public async Task TryHandleAsync_ForATooLargeBody_ShouldSayThatTheRequestBodyIsTooLarge()
    {
        // Every call has a limit, not only the import, so the text must not speak of an upload.
        BadHttpRequestException exception = new("Request body too large.", StatusCodes.Status413PayloadTooLarge);

        (_, _, ProblemDetails? problemDetails) = await HandleAsync(exception);

        problemDetails.ShouldNotBeNull().Detail.ShouldBe("The request body exceeds the maximum allowed size.");
    }

    [Fact]
    public async Task TryHandleAsync_ForOrdinaryBadRequest_ShouldStay400()
    {
        // Guards against a too-broad "too large" check.
        BadHttpRequestException exception = new(
            "Failed to read parameter \"command\" from the request body as JSON.",
            StatusCodes.Status400BadRequest,
            new JsonException("Unexpected end of JSON input."));

        (bool handled, DefaultHttpContext context, ProblemDetails? problemDetails) = await HandleAsync(exception);

        handled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        problemDetails.ShouldNotBeNull();
        problemDetails.Extensions["errorCode"].ShouldBe("Http.BadRequest");
    }

    [Fact]
    public async Task TryHandleAsync_ForNonBadHttpRequestException_ShouldNotHandle()
    {
        (bool handled, DefaultHttpContext context, ProblemDetails? problemDetails) =
            await HandleAsync(new InvalidOperationException("boom"));

        handled.ShouldBeFalse();
        problemDetails.ShouldBeNull();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
    }

    private static async Task<(bool Handled, DefaultHttpContext Context, ProblemDetails? ProblemDetails)> HandleAsync(
        Exception exception)
    {
        ProblemDetails? captured = null;
        IProblemDetailsService problemDetailsService = Substitute.For<IProblemDetailsService>();
        problemDetailsService
            .When(service => service.WriteAsync(Arg.Any<ProblemDetailsContext>()))
            .Do(call => captured = call.Arg<ProblemDetailsContext>()!.ProblemDetails);

        // Production, so the ProblemDetails carries no exception detail.
        IHostEnvironment environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns("Production");

        BadHttpRequestExceptionHandler handler = new(
            NullLogger<BadHttpRequestExceptionHandler>.Instance,
            environment,
            problemDetailsService);

        DefaultHttpContext context = new();
        bool handled = await handler.TryHandleAsync(context, exception, CancellationToken.None);

        return (handled, context, captured);
    }
}
