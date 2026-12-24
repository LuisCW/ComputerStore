using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace ComputerStore.Services.Assistant;

public record ChatRequest(string? Message);
public record CartRequest(int Id);

/// <summary>API JSON que usan el asistente y los botones «Agregar» de la tienda.</summary>
public static class StoreApi
{
    private const int MaxMessage = 400;

    public static IServiceCollection AddStoreAssistant(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AssistantLlmOptions>(configuration.GetSection("Assistant"));
        services.AddHttpClient<AssistantLlm>();
        services.AddScoped<AssistantEngine>();
        services.AddScoped<CatalogQueryService>();
        services.AddScoped<CatalogSyncService>();
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy("chat", ctx => PerClient(ctx, 40));
            o.AddPolicy("llm", ctx => PerClient(ctx, 8));
        });
        return services;
    }

    private static RateLimitPartition<string> PerClient(HttpContext ctx, int perMinute) =>
        RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1) });

    public static void MapStoreApi(this WebApplication app)
    {
        app.MapPost("/api/assistant/chat", async (ChatRequest request, AssistantEngine engine, AssistantLlm llm) =>
        {
            var message = request.Message?.Trim();
            if (string.IsNullOrEmpty(message)) return Results.BadRequest(new { error = "Escribe un mensaje." });
            if (message.Length > MaxMessage) message = message[..MaxMessage];
            var reply = await engine.HandleAsync(message);
            reply.CanExplain &= llm.Available;
            return Results.Ok(reply);
        }).RequireRateLimiting("chat");

        // Texto plano en streaming: una frase verificada por escritura.
        app.MapPost("/api/assistant/explain", async (ChatRequest request, AssistantEngine engine, AssistantLlm llm, HttpContext ctx) =>
        {
            var message = request.Message?.Trim() ?? "";
            var products = await engine.GetShownProductsAsync();
            if (!llm.Available || message.Length is 0 or > MaxMessage || products.Count == 0)
            {
                ctx.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-store";
            await foreach (var sentence in llm.ExplainAsync(message, products, engine.CurrentUse, ctx.RequestAborted))
            {
                await ctx.Response.WriteAsync(sentence, ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
        }).RequireRateLimiting("llm");

        app.MapPost("/api/cart/add", async (CartRequest request, IProductService products, LittleCarService cart) =>
        {
            var product = await products.GetProductByIdAsync(request.Id);
            if (product == null) return Results.NotFound(new { success = false, message = "Ese producto ya no está disponible." });
            if (!CatalogQueryService.IsAvailable(product))
                return Results.Conflict(new { success = false, message = $"{product.Name} está agotado." });

            var already = cart.ObtenerCarrito().Any(p => p.Id == product.Id);
            var count = cart.AgregarAlCarrito(product);
            return Results.Ok(new { success = true, cartCount = count, message = already ? $"{product.Name} ya estaba en tu carrito" : $"{product.Name} agregado al carrito" });
        });
    }
}
