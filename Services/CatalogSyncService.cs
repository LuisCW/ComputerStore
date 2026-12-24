using System.Text.Json;
using ComputerStore.Data;
using ComputerStore.Models;
using Microsoft.EntityFrameworkCore;

namespace ComputerStore.Services;

/// <summary>
/// Sincroniza Data/Catalog/catalog.json con la tabla Productos usando el SKU como clave.
/// Actualiza ficha, precio y foto de los productos existentes y crea los que falten.
/// Nunca borra productos ni modifica el stock de uno que ya exista.
/// </summary>
public class CatalogSyncService
{
    private readonly ApplicationDbContext _context;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<CatalogSyncService> _logger;

    public CatalogSyncService(ApplicationDbContext context, IWebHostEnvironment environment, ILogger<CatalogSyncService> logger)
    {
        _context = context;
        _environment = environment;
        _logger = logger;
    }

    public async Task<(int Creados, int Actualizados)> SyncAsync()
    {
        var path = Path.Combine(_environment.ContentRootPath, "Data", "Catalog", "catalog.json");
        var items = JsonSerializer.Deserialize<List<CatalogItem>>(
            await File.ReadAllTextAsync(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("catalog.json está vacío");

        var skus = items.Select(i => i.Sku).ToList();
        var existentes = await _context.Productos
            .AsTracking()
            .Include(p => p.Imagenes)
            .Where(p => p.SKU != null && skus.Contains(p.SKU))
            .ToListAsync();
        var porSku = existentes.GroupBy(p => p.SKU!).ToDictionary(g => g.Key, g => g.First());

        int creados = 0, actualizados = 0;
        var ahora = DateTime.UtcNow;

        foreach (var item in items)
        {
            if (!porSku.TryGetValue(item.Sku, out var producto))
            {
                producto = new ProductEntity
                {
                    SKU = item.Sku,
                    Stock = item.InitialStock ?? 0,
                    StockMinimo = 2,
                    // Un milisegundo de diferencia conserva el orden del archivo en "Recién llegados".
                    CreatedDate = ahora.AddMilliseconds(creados),
                    IsActive = true
                };
                _context.Productos.Add(producto);
                creados++;
            }
            else
            {
                actualizados++;
            }

            producto.Name = item.Name;
            producto.Brand = item.Brand;
            producto.Category = item.Category;
            producto.Component = item.Component;
            producto.Color = item.Color;
            producto.Description = item.Description;
            producto.Price = item.Price;
            producto.OriginalPrice = null;
            producto.Details = null!; // Vacía las columnas de la ficha anterior antes de llenar la nueva.
            producto.Details = item.Details;
            producto.Garantia = item.Warranty;
            producto.FechaActualizacion = ahora;

            // Descartar solo las fotos cuyo archivo local ya no existe.
            foreach (var rota in producto.Imagenes.Where(i => !ExisteArchivo(i.ImagenUrl)).ToList())
            {
                producto.Imagenes.Remove(rota);
                _context.ProductoImagenes.Remove(rota);
            }

            if (item.Image != null)
            {
                producto.ImageUrl = item.Image;
                foreach (var imagen in producto.Imagenes) imagen.EsPrincipal = false;

                var principal = producto.Imagenes.FirstOrDefault(i => i.ImagenUrl == item.Image);
                if (principal == null)
                {
                    principal = new ProductoImagen
                    {
                        ImagenUrl = item.Image,
                        NombreArchivo = Path.GetFileName(item.Image),
                        FechaCreacion = ahora
                    };
                    producto.Imagenes.Add(principal);
                }
                principal.AltText = item.Name;
                principal.EsPrincipal = true;
                principal.Orden = 0;
            }
            else if (!ExisteArchivo(producto.ImageUrl))
            {
                producto.ImageUrl = null;
            }
        }

        await _context.SaveChangesAsync();
        _logger.LogInformation("Catálogo sincronizado: {Creados} creados, {Actualizados} actualizados", creados, actualizados);
        return (creados, actualizados);
    }

    private bool ExisteArchivo(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return true;
        return File.Exists(Path.Combine(_environment.WebRootPath, url.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
    }

    private sealed record CatalogItem(
        string Sku, string Name, string Brand, string Category, string? Component, string? Color,
        decimal Price, string? Image, int? InitialStock, string? Warranty, string? Description,
        Dictionary<string, string> Details);
}
