using ComputerStore.Models;
using ComputerStore.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ComputerStore.Data
{
    public static class DatabaseInitializer
    {
        public static async Task InitializeAsync(IServiceProvider serviceProvider, TimeZoneInfo timeZone)
        {
            var context = serviceProvider.GetRequiredService<ApplicationDbContext>();
            var userManager = serviceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roleManager = serviceProvider.GetRequiredService<RoleManager<IdentityRole>>();

            // Aplicar migraciones para asegurar persistencia del esquema
            await context.Database.MigrateAsync();

            // Las migraciones insertan unos productos de muestra, así que una base nueva se reconoce por no tener usuarios.
            var instalacionNueva = !await userManager.Users.AnyAsync();

            // Crear roles si no existen
            var roles = new[] { "Admin", "User" };
            foreach (var role in roles)
            {
                if (!await roleManager.RoleExistsAsync(role))
                {
                    await roleManager.CreateAsync(new IdentityRole(role));
                }
            }

            // Crear usuario administrador si no existe
            var adminEmail = "admin@computerhipermegared.com";
            var adminUser = await userManager.FindByEmailAsync(adminEmail);

            // La contraseña inicial viene de la configuración (user-secrets o variable Admin__Password).
            var adminPassword = serviceProvider.GetRequiredService<IConfiguration>()["Admin:Password"];

            if (adminUser == null && string.IsNullOrWhiteSpace(adminPassword))
            {
                Console.WriteLine("No hay usuario administrador. Define Admin:Password y reinicia para crearlo.");
            }
            else if (adminUser == null)
            {
                adminUser = new ApplicationUser
                {
                    UserName = "Admin",
                    Email = adminEmail,
                    EmailConfirmed = true,
                    PrimerNombre = "Administrador",
                    PrimerApellido = "Sistema",
                    NumeroDocumento = "00000000",
                    TipoDocumento = "CC",
                    Ciudad = "Bogotá",
                    Departamento = "Cundinamarca",
                    Direccion = "Calle Principal",
                    PhoneNumber = "3001234567",
                    IsActive = true,
                    FechaRegistro = DateTime.UtcNow
                };

                var result = await userManager.CreateAsync(adminUser, adminPassword!);
                if (result.Succeeded)
                {
                    await userManager.AddToRoleAsync(adminUser, "Admin");
                    Console.WriteLine("Usuario administrador creado");
                    Console.WriteLine($"   Usuario: {adminUser.UserName}");
                    Console.WriteLine($"   Email: {adminUser.Email}");
                }
            }
            else
            {
                // Verificar que el admin tenga el rol
                if (!await userManager.IsInRoleAsync(adminUser, "Admin"))
                {
                    await userManager.AddToRoleAsync(adminUser, "Admin");
                }
                Console.WriteLine("Usuario administrador ya existe");
                Console.WriteLine($"   Usuario: {adminUser.UserName}");
                Console.WriteLine($"   Email: {adminUser.Email}");
            }

            // Verificar si ya existen productos
            if (instalacionNueva || !await context.Productos.AnyAsync())
            {
                Console.WriteLine("Instalación nueva: cargando el catálogo inicial...");
                await serviceProvider.GetRequiredService<CatalogSyncService>().SyncAsync();
                // Muestra repetida: el catálogo ya trae el Ryzen 9 7900X con otro SKU.
                await context.Productos.Where(p => p.SKU == "AMD-RYZ-005")
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false));
            }
            else
            {
                Console.WriteLine("Los productos ya existen en la base de datos");
            }

            Console.WriteLine("Base de datos inicializada correctamente");
        }
    }
}