using ComputerStore.Models;
using ComputerStore.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace ComputerStore.Pages
{
    public class ProductsModel : BasePageModel
    {
        private const int TamanoPagina = 24;
        private readonly CatalogQueryService _catalogo;

        [BindProperty(SupportsGet = true)] public string? Q { get; set; }
        [BindProperty(SupportsGet = true)] public string? Category { get; set; }
        [BindProperty(SupportsGet = true)] public string? Component { get; set; }
        [BindProperty(SupportsGet = true)] public string? Brand { get; set; }
        [BindProperty(SupportsGet = true)] public decimal? Min { get; set; }
        [BindProperty(SupportsGet = true)] public decimal? Max { get; set; }
        [BindProperty(SupportsGet = true)] public bool Available { get; set; }
        [BindProperty(SupportsGet = true)] public string? Sort { get; set; }
        // "page" es un nombre reservado por el enrutador de Razor Pages.
        [BindProperty(SupportsGet = true, Name = "p")] public int Pagina { get; set; } = 1;

        public List<Products> Productos { get; private set; } = new();
        public List<string> Categorias { get; private set; } = new();
        public List<string> Tipos { get; private set; } = new();
        public List<string> Marcas { get; private set; } = new();
        public int Total { get; private set; }
        public int TotalPaginas { get; private set; }

        public ProductsModel(CatalogQueryService catalogo, SignInManager<ApplicationUser> signInManager) : base(signInManager)
        {
            _catalogo = catalogo;
        }

        public async Task OnGetAsync(string? search)
        {
            Q ??= search; // Enlaces antiguos.

            var enCategoria = await _catalogo.SearchAsync(new CatalogFilter(Category: Category));
            Categorias = (await _catalogo.GetAllAsync()).Select(p => p.Category).Distinct().Order().ToList();
            Tipos = enCategoria.Select(p => p.Component).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().Order().ToList();
            // Al cambiar de categoría, un tipo que no existe en la nueva dejaría la lista vacía.
            if (!Tipos.Contains(Component ?? "", StringComparer.OrdinalIgnoreCase)) Component = null;
            Marcas = enCategoria.SelectMany(CatalogQueryService.Brands).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();

            var resultado = await _catalogo.SearchAsync(new CatalogFilter(Q, Category, Brand, Component, Min, Max, Available, Sort));
            Total = resultado.Count;
            TotalPaginas = Math.Max(1, (int)Math.Ceiling(Total / (double)TamanoPagina));
            Pagina = Math.Clamp(Pagina, 1, TotalPaginas);
            Productos = resultado.Skip((Pagina - 1) * TamanoPagina).Take(TamanoPagina).ToList();
        }

        public string UrlPagina(int pagina)
        {
            var q = new Dictionary<string, string?>
            {
                ["q"] = Q, ["category"] = Category, ["component"] = Component, ["brand"] = Brand,
                ["min"] = Min?.ToString("0"), ["max"] = Max?.ToString("0"),
                ["available"] = Available ? "true" : null, ["sort"] = Sort, ["p"] = pagina > 1 ? pagina.ToString() : null
            };
            return "/Products" + QueryString.Create(q.Where(x => !string.IsNullOrEmpty(x.Value)));
        }
    }
}
