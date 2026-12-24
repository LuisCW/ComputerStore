using ComputerStore.Models;
using ComputerStore.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace ComputerStore.Pages
{
    public record CategoriaPortada(string Nombre, int Cantidad, decimal Desde, Products Muestra);

    public class IndexModel : BasePageModel
    {
        private static readonly string[] OrdenCategorias = { "Laptops", "Computadores", "Monitores", "Componentes", "Periféricos", "Accesorios" };
        private readonly CatalogQueryService _catalogo;

        public Products? Destacado { get; private set; }
        public List<CategoriaPortada> Categorias { get; private set; } = new();
        public List<Products> MasVendidos { get; private set; } = new();
        public List<Products> Nuevos { get; private set; } = new();

        public IndexModel(CatalogQueryService catalogo, SignInManager<ApplicationUser> signInManager) : base(signInManager)
        {
            _catalogo = catalogo;
        }

        public async Task OnGetAsync()
        {
            var disponibles = (await _catalogo.GetAllAsync()).Where(CatalogQueryService.IsAvailable).ToList();

            Categorias = OrdenCategorias
                .Select(nombre => (nombre, items: disponibles.Where(p => p.Category == nombre).ToList()))
                .Where(c => c.items.Count > 0)
                .Select(c => new CategoriaPortada(c.nombre, c.items.Count, c.items.Min(p => p.Price),
                    c.items.FirstOrDefault(p => !string.IsNullOrEmpty(p.ImageUrl)) ?? c.items[0]))
                .ToList();

            MasVendidos = (await _catalogo.GetBestSellersAsync(9)).ToList();
            Destacado = MasVendidos.FirstOrDefault(p => p.Category == "Laptops" && !string.IsNullOrEmpty(p.ImageUrl)) ?? MasVendidos.FirstOrDefault();
            MasVendidos = MasVendidos.Where(p => p.Id != Destacado?.Id).Take(8).ToList();
            var yaMostrados = MasVendidos.Select(p => p.Id).ToHashSet();
            Nuevos = disponibles.Where(p => p.Id != Destacado?.Id && !yaMostrados.Contains(p.Id)).Take(8).ToList();
        }

        public Task<IActionResult> OnPostLogout(string? returnUrl = null) => HandleLogout(returnUrl);
    }
}
