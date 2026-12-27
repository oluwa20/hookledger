using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.OpenApi;

namespace HookLedger.Api;

/// <summary>
/// The OpenAPI document at /openapi/v1.json and Swagger UI at /swagger. Both are public: they describe
/// the endpoints and hold no secret. The admin endpoints stay behind X-Admin-Key, which whoever runs
/// HookLedger types into Swagger's Authorize box.
/// </summary>
public static class ApiDocs
{
    public const string DemoTag = "Demo";
    public const string WebhooksTag = "Webhooks";
    public const string AdminTag = "Admin";
    public const string HealthTag = "Health";

    private const string AdminKeyScheme = "AdminKey";
    private const string Json = "application/json";
    private const string ProblemJson = "application/problem+json";

    private const string Intro =
        """
        HookLedger takes payment webhooks from Stripe and Lemon Squeezy, checks each signature, stores each event once and applies it to the right payment, whatever order the events arrive in.

        **Start with the Demo endpoints.** They need no key. Open one, press *Try it out*, then *Execute*, and it runs on the live system on Azure. No real money moves.

        [Back to the live demo](/) · [Source code on GitHub](https://github.com/oluwa20/hookledger)
        """;

    public static IServiceCollection AddApiDocs(this IServiceCollection services)
    {
        // Numbers are numbers in this API, so the document shouldn't offer them as strings too.
        services.ConfigureHttpJsonOptions(json => json.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);

        return services.AddOpenApi("v1", options => options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info = new OpenApiInfo { Title = "HookLedger API", Version = "v1", Description = Intro };

            // With no server listed, "Try it out" calls the host the page came from.
            document.Servers = [];

            document.Tags = new HashSet<OpenApiTag>
            {
                new() { Name = DemoTag, Description = "Send sample events and watch them land. Open to everyone, with a limit per visitor." },
                new() { Name = WebhooksTag, Description = "Where Stripe and Lemon Squeezy deliver. Every call must be signed." },
                new() { Name = AdminTag, Description = "Look-ups and replay for whoever runs HookLedger. Needs the admin key." },
                new() { Name = HealthTag, Description = "Probes for Azure. Neither touches the database." },
            };

            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[AdminKeyScheme] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = AdminEndpoints.KeyHeader,
                Description = "Only for the Admin endpoints. The key belongs to whoever runs this copy of HookLedger.",
            };

            // Health checks aren't described by ASP.NET Core, so they are written in by hand.
            document.Paths["/healthz"] = Probe("GetLiveness", "Is the app running?", "Answers as soon as the process is up.");
            document.Paths["/readyz"] = Probe("GetReadiness", "Is the app ready for webhooks?", "Checks that a signing secret is loaded.", canFail: true);
            return Task.CompletedTask;
        }));
    }

    public static WebApplication UseApiDocs(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseSwaggerUI(ui =>
        {
            ui.RoutePrefix = "swagger";
            ui.SwaggerEndpoint("/openapi/v1.json", "HookLedger API v1");
            ui.DocumentTitle = "HookLedger API: Swagger";
            ui.HeadContent =
                """
                <meta name="viewport" content="width=device-width, initial-scale=1">
                    <meta name="description" content="The HookLedger API in Swagger: demo, webhook, admin and health endpoints you can read and try.">
                    <meta name="theme-color" content="#ffcb1f">
                    <link rel="icon" type="image/svg+xml" href="/favicon.svg?v=2">
                """;
            ui.InjectStylesheet("/swagger.css");
            ui.EnableDeepLinking();
            ui.DisplayRequestDuration();
            ui.DefaultModelsExpandDepth(-1);
        });
        app.MapOpenApi();
        return app;
    }

    /// <summary>Marks an endpoint as needing the admin key.</summary>
    public static RouteHandlerBuilder NeedsAdminKey(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, context, _) =>
        {
            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(AdminKeyScheme, context.Document)] = [],
            });
            Describe(operation, StatusCodes.Status401Unauthorized, "The admin key is missing or wrong.");
            return Task.CompletedTask;
        });

    /// <summary>Says what a status code means here, with an example of its body when it has one.</summary>
    public static RouteHandlerBuilder Answers(this RouteHandlerBuilder endpoint, int statusCode, string meaning, string? example = null) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            Describe(operation, statusCode, meaning, example);
            return Task.CompletedTask;
        });

    /// <summary>Describes a route or query parameter, with the values it accepts when there is a fixed list.</summary>
    public static RouteHandlerBuilder Takes(this RouteHandlerBuilder endpoint, string name, string meaning, string? example = null, params string[] allowed) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            if (operation.Parameters?.FirstOrDefault(p => p.Name == name) is OpenApiParameter parameter)
            {
                parameter.Description = meaning;
                if (example is not null)
                {
                    parameter.Example = JsonValue.Create(example);
                }

                if (allowed.Length > 0 && parameter.Schema is OpenApiSchema schema)
                {
                    schema.Enum = [.. allowed.Select(a => (JsonNode)JsonValue.Create(a)!)];
                }
            }

            return Task.CompletedTask;
        });

    /// <summary>Adds a header the handler reads from the raw request.</summary>
    public static RouteHandlerBuilder TakesHeader(this RouteHandlerBuilder endpoint, string name, string meaning) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = name,
                In = ParameterLocation.Header,
                Description = meaning,
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            });
            return Task.CompletedTask;
        });

    /// <summary>Gives the request body one or more named examples.</summary>
    public static RouteHandlerBuilder TakesBody(this RouteHandlerBuilder endpoint, string meaning, params (string Name, string Json)[] examples) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            var schema = operation.RequestBody?.Content is { } existing && existing.TryGetValue(Json, out var current)
                ? current.Schema
                : new OpenApiSchema { Type = JsonSchemaType.Object };

            operation.RequestBody = new OpenApiRequestBody
            {
                Description = meaning,
                Required = true,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    [Json] = new()
                    {
                        Schema = schema,
                        Examples = examples.ToDictionary(
                            e => e.Name,
                            e => (IOpenApiExample)new OpenApiExample { Summary = e.Name, Value = JsonNode.Parse(e.Json) }),
                    },
                },
            };
            return Task.CompletedTask;
        });

    private static void Describe(OpenApiOperation operation, int statusCode, string meaning, string? example = null)
    {
        operation.Responses ??= [];
        var code = statusCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!operation.Responses.TryGetValue(code, out var found) || found is not OpenApiResponse response)
        {
            response = new OpenApiResponse();
            operation.Responses[code] = response;
        }

        response.Description = meaning;
        if (example is null || response.Content is null)
        {
            return;
        }

        foreach (var type in new[] { Json, ProblemJson })
        {
            if (response.Content.TryGetValue(type, out var media))
            {
                media.Example = JsonNode.Parse(example);
            }
        }
    }

    private static OpenApiPathItem Probe(string id, string summary, string description, bool canFail = false)
    {
        var responses = new OpenApiResponses { ["200"] = PlainText("Yes.", "Healthy") };
        if (canFail)
        {
            responses["503"] = PlainText("Not yet: no signing secret is set.", "Unhealthy");
        }

        return new OpenApiPathItem
        {
            Operations = new Dictionary<HttpMethod, OpenApiOperation>
            {
                [HttpMethod.Get] = new()
                {
                    OperationId = id,
                    Summary = summary,
                    Description = description,
                    Tags = new HashSet<OpenApiTagReference> { new(HealthTag) },
                    Responses = responses,
                },
            },
        };
    }

    private static OpenApiResponse PlainText(string meaning, string example) => new()
    {
        Description = meaning,
        Content = new Dictionary<string, OpenApiMediaType>
        {
            ["text/plain"] = new() { Schema = new OpenApiSchema { Type = JsonSchemaType.String }, Example = JsonValue.Create(example) },
        },
    };
}
