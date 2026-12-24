using ComputerStore.Models;
using ComputerStore.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ComputerStore.Pages
{
    public class ProductModel : PageModel
    {
        private readonly IProductService _productos;
        private readonly CatalogQueryService _catalogo;

        public Products Producto { get; private set; } = new();
        public List<Products> Similares { get; private set; } = new();

        public ProductModel(IProductService productos, CatalogQueryService catalogo)
        {
            _productos = productos;
            _catalogo = catalogo;
        }

        public async Task<IActionResult> OnGetAsync(int id)
        {
            var producto = await _productos.GetProductByIdAsync(id);
            if (producto == null)
            {
                TempData["ErrorMessage"] = "Ese producto ya no está en el catálogo.";
                return Redirect("/Products");
            }
            Producto = producto;
            Similares = (await _catalogo.GetAllAsync())
                .Where(p => p.Id != id && p.Category == producto.Category && CatalogQueryService.IsAvailable(p))
                .OrderByDescending(p => p.Component == producto.Component)
                .ThenBy(p => Math.Abs(p.Price - producto.Price))
                .Take(4).ToList();
            return Page();
        }
    }
}
