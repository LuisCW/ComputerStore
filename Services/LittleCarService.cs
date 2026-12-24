using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ComputerStore.Models;
using System.Collections.Concurrent;
using System.Text.Json;

namespace ComputerStore.Services
{
    public class LittleCarService
    {
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly ILogger<LittleCarService> _logger;
        private const string CarritoKey = "Carrito";
        private const string UltimaCompraKey = "UltimaCompra";
        private const string UltimoTotalKey = "UltimoTotal";
        private const string HistorialComprasKey = "HistorialCompras";
        
        // Cache estático para persistencia entre instancias
        private static readonly ConcurrentDictionary<string, List<Products>> _staticCache = new();
        private static readonly ConcurrentDictionary<string, List<CompraHistorial>> _historialCache = new();
        private static readonly object _lock = new object();

        public LittleCarService(IHttpContextAccessor httpContextAccessor, ILogger<LittleCarService> logger)
        {
            _httpContextAccessor = httpContextAccessor;
            _logger = logger;
        }

        // SOLUCIÓN: Opciones de serialización consistentes
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = false
            // NO usar PropertyNamingPolicy para mantener PascalCase original
        };

        // Método para obtener el carrito actual de la sesión
        public List<Products> ObtenerCarrito()
        {
            var json = _httpContextAccessor.HttpContext?.Session.GetString(CarritoKey);
            if (string.IsNullOrEmpty(json)) return new List<Products>();
            try
            {
                var carrito = JsonSerializer.Deserialize<List<Products>>(json, JsonOptions) ?? new List<Products>();
                return carrito.Where(p => p != null && p.Id > 0).ToList();
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "El carrito guardado en la sesión no se pudo leer");
                return new List<Products>();
            }
        }

        // Método para obtener el número de productos en el carrito
        public int ObtenerCantidadProductos()
        {
            try
            {
                var carrito = ObtenerCarrito();
                var cantidad = carrito.Count;
                _logger.LogDebug("Cantidad de productos en carrito: {Cantidad}", cantidad);
                return cantidad;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al obtener cantidad de productos");
                return 0;
            }
        }

        // Agrega una unidad del producto; si ya estaba, el carrito no cambia.
        public int AgregarAlCarrito(Products producto)
        {
            ArgumentNullException.ThrowIfNull(producto);

            var carrito = ObtenerCarrito();
            if (carrito.Any(p => p.Id == producto.Id)) return carrito.Count;

            // Copia sin las imágenes secundarias, que no hacen falta en la sesión.
            carrito.Add(new Products
            {
                Id = producto.Id,
                Name = producto.Name,
                Category = producto.Category,
                Price = producto.Price,
                OriginalPrice = producto.OriginalPrice,
                ImageUrl = producto.ImageUrl,
                Description = producto.Description,
                Brand = producto.Brand,
                Component = producto.Component,
                Color = producto.Color,
                Availability = producto.Availability,
                Stock = producto.Stock,
                Details = producto.Details != null ? new Dictionary<string, string>(producto.Details) : new Dictionary<string, string>()
            });
            GuardarCarrito(carrito);
            _logger.LogInformation("Producto {Id} agregado al carrito ({Count} en total)", producto.Id, carrito.Count);
            return carrito.Count;
        }

        private void GuardarCarrito(List<Products> carrito)
        {
            var session = _httpContextAccessor.HttpContext?.Session
                ?? throw new InvalidOperationException("No hay una sesión HTTP disponible");
            session.SetString(CarritoKey, JsonSerializer.Serialize(carrito, JsonOptions));
        }

        // Método mejorado para eliminar un producto del carrito
        public int EliminarDelCarrito(int id)
        {
            try
            {
                var carrito = ObtenerCarrito();
                var productoAEliminar = carrito.FirstOrDefault(p => p.Id == id);
                
                if (productoAEliminar != null)
                {
                    carrito.Remove(productoAEliminar);
                    GuardarCarrito(carrito);
                    
                    _logger.LogInformation("Producto {ProductoId} eliminado del carrito. Productos restantes: {Count}", 
                        id, carrito.Count);
                }
                else
                {
                    _logger.LogWarning("Intento de eliminar producto inexistente del carrito: {ProductoId}", id);
                }

                return carrito.Count;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al eliminar producto {ProductoId} del carrito", id);
                throw;
            }
        }

        // Método para vaciar el carrito
        public void VaciarCarrito()
  {
       try
       {
      var session = _httpContextAccessor.HttpContext?.Session;
      if (session != null)
              {
      var cantidadAnterior = ObtenerCantidadProductos();
    session.Remove(CarritoKey);
       
         // Limpiar cache estático
       var sessionId = session.Id;
if (!string.IsNullOrEmpty(sessionId))
      {
    lock (_lock)
                {
     _staticCache.TryRemove(sessionId, out _);
    }
           }

      _logger.LogInformation("Carrito vaciado. Productos eliminados: {Count}", cantidadAnterior);
      }
            }
      catch (Exception ex)
            {
      _logger.LogError(ex, "Error al vaciar el carrito");
        throw;
      }
        }

        // Método mejorado para obtener el total del carrito
        public decimal ObtenerTotal()
        {
            try
            {
                var carrito = ObtenerCarrito();
                // Price ya es el precio final (con descuento si aplica)
                var total = carrito.Sum(p => p.Price);
                
                _logger.LogDebug("Total del carrito calculado: {Total:C}", total);
                return total;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al calcular el total del carrito");
                return 0;
            }
        }

        // Método mejorado para guardar la última compra
        public void GuardarUltimaCompra(List<Products> productos)
        {
            try
            {
                if (productos == null || !productos.Any())
                {
                    _logger.LogWarning("Intento de guardar compra vacía o nula");
                    return;
                }

                var session = _httpContextAccessor.HttpContext?.Session;
                if (session == null) return;

                var productosJson = JsonSerializer.Serialize(productos, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });

                var total = productos.Sum(p => p.Price);

                session.SetString(UltimaCompraKey, productosJson);
                session.SetString(UltimoTotalKey, total.ToString());

                // Agregar al historial
                AgregarAlHistorialCompras(productos, total);

                _logger.LogInformation("Última compra guardada con {Count} productos, total: {Total:C}", 
                    productos.Count, total);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al guardar la última compra");
            }
        }

        // Método para obtener la última compra
        public List<Products> ObtenerUltimaCompra()
        {
            try
            {
                var session = _httpContextAccessor.HttpContext?.Session;
                if (session == null) return new List<Products>();

                var productosJson = session.GetString(UltimaCompraKey);
                if (string.IsNullOrEmpty(productosJson))
                {
                    return new List<Products>();
                }

                var productos = JsonSerializer.Deserialize<List<Products>>(productosJson) ?? new List<Products>();
                _logger.LogDebug("Última compra obtenida con {Count} productos", productos.Count);
                
                return productos;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al obtener la última compra");
                return new List<Products>();
            }
        }

        // Método para obtener el último total
        public decimal ObtenerUltimoTotal()
        {
            try
            {
                var session = _httpContextAccessor.HttpContext?.Session;
                if (session == null) return 0;

                var totalString = session.GetString(UltimoTotalKey);
                if (decimal.TryParse(totalString, out decimal total))
                {
                    return total;
                }

                // Fallback: calcular desde la última compra
                var ultimaCompra = ObtenerUltimaCompra();
                return ultimaCompra.Sum(p => p.Price);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al obtener el último total");
                return 0;
            }
        }

        // Nuevo método para agregar al historial de compras
        private void AgregarAlHistorialCompras(List<Products> productos, decimal total)
        {
            try
            {
                var session = _httpContextAccessor.HttpContext?.Session;
                if (session == null) return;

                var compra = new CompraHistorial
                {
                    Id = Guid.NewGuid().ToString(),
                    Fecha = DateTime.UtcNow,
                    Productos = new List<Products>(productos),
                    Total = total,
                    Estado = "Completada"
                };

                var historialJson = session.GetString(HistorialComprasKey);
                var historial = string.IsNullOrEmpty(historialJson) 
                    ? new List<CompraHistorial>() 
                    : JsonSerializer.Deserialize<List<CompraHistorial>>(historialJson) ?? new List<CompraHistorial>();

                historial.Add(compra);

                // Mantener solo las últimas 20 compras
                if (historial.Count > 20)
                {
                    historial = historial.OrderByDescending(c => c.Fecha).Take(20).ToList();
                }

                var nuevoHistorialJson = JsonSerializer.Serialize(historial);
                session.SetString(HistorialComprasKey, nuevoHistorialJson);

                _logger.LogInformation("Compra agregada al historial: {CompraId}", compra.Id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al agregar compra al historial");
            }
        }

        // Nuevo método para obtener historial de compras
        public List<CompraHistorial> ObtenerHistorialCompras()
        {
            try
            {
                var session = _httpContextAccessor.HttpContext?.Session;
                if (session == null) return new List<CompraHistorial>();

                var historialJson = session.GetString(HistorialComprasKey);
                if (string.IsNullOrEmpty(historialJson))
                {
                    return new List<CompraHistorial>();
                }

                var historial = JsonSerializer.Deserialize<List<CompraHistorial>>(historialJson) ?? new List<CompraHistorial>();
                return historial.OrderByDescending(c => c.Fecha).ToList();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al obtener historial de compras");
                return new List<CompraHistorial>();
            }
        }

        // Método para validar la integridad del carrito
        public bool ValidarCarrito()
        {
            try
            {
                var carrito = ObtenerCarrito();
                
                // Verificar que todos los productos tengan datos válidos
                var carritoValido = carrito.All(p => 
                    p != null && 
                    p.Id > 0 && 
                    !string.IsNullOrEmpty(p.Name) && 
                    p.Price > 0);

                if (!carritoValido)
                {
                    _logger.LogWarning("Carrito contiene productos inválidos");
                    
                    // Limpiar productos inválidos
                    var carritoLimpio = carrito.Where(p => 
                        p != null && 
                        p.Id > 0 && 
                        !string.IsNullOrEmpty(p.Name) && 
                        p.Price > 0).ToList();
                    
                    GuardarCarrito(carritoLimpio);
                }

                return carritoValido;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al validar el carrito");
                return false;
            }
        }

        // Método para obtener estadísticas del carrito
        public object ObtenerEstadisticasCarrito()
        {
            try
            {
                var carrito = ObtenerCarrito();
                
                return new
                {
                    CantidadProductos = carrito.Count,
                    Total = carrito.Sum(p => p.Price),
                    PromedioPrecios = carrito.Any() ? carrito.Average(p => p.Price) : 0,
                    ProductoMasCaro = carrito.OrderByDescending(p => p.Price).FirstOrDefault(),
                    ProductoMasBarato = carrito.OrderBy(p => p.Price).FirstOrDefault(),
                    CategoriasPorConteo = carrito.GroupBy(p => p.Category)
                        .Select(g => new { Categoria = g.Key, Cantidad = g.Count() })
                        .OrderByDescending(x => x.Cantidad)
                        .ToList(),
                    MarcasPorConteo = carrito.GroupBy(p => p.Brand)
                        .Select(g => new { Marca = g.Key, Cantidad = g.Count() })
                        .OrderByDescending(x => x.Cantidad)
                        .ToList()
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al obtener estadísticas del carrito");
                return new { Error = "No se pudieron obtener las estadísticas" };
            }
        }

        // Método para limpiar cache antiguo
        public static void LimpiarCacheAntiguo()
        {
            lock (_lock)
            {
                var keysToRemove = new List<string>();
                
                foreach (var kvp in _staticCache)
                {
                    // Lógica para determinar si una entrada es antigua
                    // Por simplicidad, mantenemos solo las últimas 100 entradas
                    if (_staticCache.Count > 100)
                    {
                        keysToRemove.Add(kvp.Key);
                    }
                }

                foreach (var key in keysToRemove.Take(_staticCache.Count - 100))
                {
                    _staticCache.TryRemove(key, out _);
                }
            }
        }
    }

    // Clase para el historial de compras
    public class CompraHistorial
    {
        public string Id { get; set; } = string.Empty;
public DateTime Fecha { get; set; }
        public List<Products> Productos { get; set; } = new();
        public decimal Total { get; set; }
        public string Estado { get; set; } = string.Empty;
     public string? NumeroOrden { get; set; }
  public string? MetodoPago { get; set; }
    }
}