using System.Net.Http.Headers;
using System.Text.Json;
using JustGitNet.Access;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Repos;
using Microsoft.AspNetCore.Http.Features;

namespace JustGitNet.Api;

/// <summary>Of its own, so that a user's agent and build server do not take each other's room.</summary>
public sealed class StatusLimiter() : CallLimiter(atOnce: 4, waiting: 50, perMinute: 300);

/// <summary>
/// Where a build server says how a commit did. The address and the fields are those of GitHub's commit statuses, because
/// that is what such programs already know. Like git it takes an access token, and never the web session.
/// </summary>
public static class StatusEndpoint
{
    public const string Path = "/api/v3";

    private const int MaxBodyLength = 16 * 1024;

    public static void MapStatuses(this WebApplication app) =>
        app.MapPost(Path + "/repos/{owner}/{repo}/statuses/{commit}", SaveAsync);

    private static async Task<IResult> SaveAsync(
        HttpContext context, string owner, string repo, string commit,
        AccessTokenService tokens, AccessService access, CheckService checks, StatusLimiter limiter, TokenFailureLog failures)
    {
        var ct = context.RequestAborted;
        var header = context.Request.Headers.Authorization.ToString();
        var token = AuthenticationHeaderValue.TryParse(header, out var given)
            && (given.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) || given.Scheme.Equals("token", StringComparison.OrdinalIgnoreCase)) ? given.Parameter : null;
        if (string.IsNullOrEmpty(token) || await tokens.LoginAsync(token, ct) is not { } login)
        {
            if (header.Length > 0)
            {
                failures.Add("API", ClientIp.Of(context));
            }

            context.Response.Headers.WWWAuthenticate = "Bearer realm=\"JustGitNet\"";
            return Refuse(StatusCodes.Status401Unauthorized, "Send an access token as \"Authorization: Bearer jgn_...\".");
        }

        using var lease = await limiter.EnterAsync(login.User.Id, ct);
        if (!lease.IsAcquired)
        {
            context.Response.Headers.RetryAfter = "10";
            return Refuse(StatusCodes.Status429TooManyRequests, "Too many requests. Wait a few seconds.");
        }

        // One answer for what is not there and for what may not be known.
        if (await access.FindAsync(login.User, owner, repo, ct) is not { } found || !login.Covers(found.Repo))
        {
            return Refuse(StatusCodes.Status404NotFound, "There is no such repository, or this token may not open it.");
        }

        if (login.Rights != TokenRights.Write)
        {
            return Refuse(StatusCodes.Status403Forbidden, "This token may not save results. It takes one that may read and write.");
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = MaxBodyLength;
        }

        JsonDocument body;
        try
        {
            body = await JsonDocument.ParseAsync(context.Request.Body, new JsonDocumentOptions { MaxDepth = 8 }, ct);
        }
        catch (JsonException)
        {
            return Refuse(StatusCodes.Status400BadRequest, "The body is not valid JSON.");
        }
        catch (BadHttpRequestException error)
        {
            return Refuse(error.StatusCode, "The request cannot be read, or is too long.");
        }

        using (body)
        {
            var fields = body.RootElement;
            if (fields.ValueKind != JsonValueKind.Object)
            {
                return Refuse(StatusCodes.Status400BadRequest, "Expected one JSON object.");
            }

            CheckState? state = Text(fields, "state") switch
            {
                "success" => CheckState.Success,
                "pending" => CheckState.Pending,
                "failure" or "error" => CheckState.Failure,
                _ => null,
            };
            if (state is not { } known)
            {
                return Refuse(StatusCodes.Status422UnprocessableEntity, "The state must be pending, success, failure or error.");
            }

            var name = Text(fields, "context") is { Length: > 0 } context_ ? context_.Trim() : "default";
            var link = Text(fields, "target_url") is { Length: > 0 } address ? address : null;
            var result = await checks.SaveAsync(login.User, found, commit, name, known, Text(fields, "description") ?? "", link, ct);
            return result.Status switch
            {
                OpStatus.Ok => Results.Json(
                    new { state = Text(fields, "state"), context = name, description = Text(fields, "description"), target_url = link, sha = commit }, statusCode: StatusCodes.Status201Created),
                OpStatus.Invalid => Refuse(StatusCodes.Status422UnprocessableEntity, result.Message!),
                OpStatus.Forbidden => Refuse(StatusCodes.Status403Forbidden, "You may not write to this repository, or it is archived."),
                _ => Refuse(StatusCodes.Status404NotFound, "No branch or tag has this commit. Send the whole id."),
            };
        }
    }

    private static string? Text(JsonElement fields, string name) =>
        fields.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IResult Refuse(int status, string message) => Results.Json(new { message }, statusCode: status);
}
