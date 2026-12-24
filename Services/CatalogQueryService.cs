using System.Globalization;
using System.Text;
using ComputerStore.Data;
using ComputerStore.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ComputerStore.Services;

public record CatalogFilter(
    string? Search = null, string? Category = null, string? Brand = null, string? Component = null,
    decimal? MinPrice = null, decimal? MaxPrice = null, bool OnlyAvailable = false, string? Sort = null);

/// <summary>
/// Consultas del catálogo para la tienda y el asistente. Trabaja sobre una copia en memoria de
/// los productos activos que se renueva cada minuto; el stock se vuelve a validar al agregar al carrito.
/// </summary>
public class CatalogQueryService
{
    public const string CacheKey = "catalogo_activo";
    private readonly ApplicationDbContext _context;
    private readonly IMemoryCache _cache;

    public CatalogQueryService(ApplicationDbContext context, IMemoryCache cache)
    {
        _context = context;
        _cache = cache;
    }

    public async Task<IReadOnlyList<Products>> GetAllAsync()
    {
        if (_cache.TryGetValue(CacheKey, out IReadOnlyList<Products>? cached) && cached != null) return cached;

        var entidades = await _context.Productos
            .AsNoTracking()
            .Include(p => p.Imagenes.OrderBy(i => i.Orden))
            .Where(p => p.IsActive)
            .OrderByDescending(p => p.CreatedDate)
            .ToListAsync();
        IReadOnlyList<Products> productos = entidades.Select(p => p.ToProducts()).ToList();

        _cache.Set(CacheKey, productos, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1)
        });
        return productos;
    }

    public async Task<List<Products>> SearchAsync(CatalogFilter f)
    {
        IEnumerable<Products> q = await GetAllAsync();

        if (!string.IsNullOrWhiteSpace(f.Category)) q = q.Where(p => Normalize(p.Category) == Normalize(f.Category));
        if (!string.IsNullOrWhiteSpace(f.Component)) q = q.Where(p => Normalize(p.Component) == Normalize(f.Component));
        if (!string.IsNullOrWhiteSpace(f.Brand)) q = q.Where(p => Brands(p).Any(b => Normalize(b) == Normalize(f.Brand)));
        if (f.MinPrice > 0) q = q.Where(p => p.Price >= f.MinPrice);
        if (f.MaxPrice > 0) q = q.Where(p => p.Price <= f.MaxPrice);
        if (f.OnlyAvailable) q = q.Where(IsAvailable);

        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var palabras = Normalize(f.Search).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                // En la tienda la categoría se llama "Laptops", aunque casi todos escriben "portátil".
                .Select(w => w is "portatil" or "portatiles" or "laptop" or "notebook" ? "laptops" : w).ToArray();
            var candidatos = q.ToList();
            // Primero lo que coincide por nombre, marca o tipo; la descripción solo cuenta si no hay nada más.
            // Así "portatil" no trae un hub "para portátil".
            var directos = candidatos.Where(p => Contiene($"{p.Name} {p.Brand} {p.Category} {p.Component}")).ToList();
            q = directos.Count > 0 ? directos : candidatos.Where(p => Contiene(SearchText(p)));

            bool Contiene(string texto) => palabras.All(Normalize(texto).Contains);
        }

        return (f.Sort switch
        {
            "precio-asc" => q.OrderBy(p => p.Price),
            "precio-desc" => q.OrderByDescending(p => p.Price),
            "nombre" => q.OrderBy(p => p.Name),
            _ => q
        }).ToList();
    }

    /// <summary>Productos con más unidades en pedidos; completa con el resto si hay pocas ventas.</summary>
    public async Task<List<Products>> GetBestSellersAsync(int count)
    {
        var ventas = await _context.PedidoDetalles
            .AsNoTracking()
            .GroupBy(d => d.ProductoId)
            .Select(g => new { Id = g.Key, Unidades = g.Sum(d => d.Cantidad) })
            .ToDictionaryAsync(x => x.Id, x => x.Unidades);

        return (await GetAllAsync())
            .Where(IsAvailable)
            .OrderByDescending(p => ventas.GetValueOrDefault(p.Id))
            .Take(count).ToList();
    }

    public static bool IsAvailable(Products p) =>
        p.Stock > 0 && !string.Equals(p.Availability?.Trim(), "Agotado", StringComparison.OrdinalIgnoreCase);

    public static string[] Brands(Products p) =>
        (p.Brand ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static string SearchText(Products p) =>
        Normalize($"{p.Name} {p.Brand} {p.Category} {p.Component} {p.Description} {string.Join(' ', p.Details.Values)}");

    /// <summary>Minúsculas y sin tildes, para comparar texto en español.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
