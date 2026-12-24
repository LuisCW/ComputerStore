using ComputerStore.Models;

namespace ComputerStore.Services.Assistant;

/// <summary>
/// Consejo breve y honesto sobre un producto según el uso que busca el cliente:
/// para qué alcanza y dónde se queda corto. Se deduce de la ficha, sin modelo de lenguaje.
/// </summary>
public static class ProductAdvice
{
    public static string? For(Products p, string? use)
    {
        var category = CatalogQueryService.Normalize(p.Category);
        if (category is "laptops" or "computadores") return use == null ? null : ForComputer(p, use);
        if (category == "monitores") return ForMonitor(p, use);
        if (CatalogQueryService.Normalize(p.Component) == "tarjeta grafica") return ForGames(AssistantEngine.GpuTier(p));
        return null;
    }

    private static string ForComputer(Products p, string use)
    {
        var ram = AssistantEngine.RamGb(p);
        var gpu = AssistantEngine.GpuTier(p);
        var dedicated = gpu >= 2;
        var notes = new List<string>();

        switch (use)
        {
            case "gaming":
                notes.Add(ForGames(gpu));
                if (dedicated && ram is > 0 and < 16) notes.Add($"Sus {ram} GB de RAM son justos para juegos recientes; pregunta si se puede ampliar.");
                break;
            case "creacion":
                notes.Add(gpu >= 4 ? "La gráfica dedicada acelera la edición de video y el 3D."
                    : dedicated ? "Sirve para editar en Full HD y para 3D sencillo."
                    : "Bien para diseño 2D, fotos y videos cortos; el render 3D será lento.");
                if (ram is > 0 and < 16) notes.Add($"Con {ram} GB de RAM los proyectos grandes irán lentos.");
                else if (ram >= 32) notes.Add($"Sus {ram} GB de RAM ayudan con archivos pesados.");
                break;
            case "programacion":
                notes.Add(ram >= 32 ? "Memoria de sobra para contenedores y máquinas virtuales."
                    : ram >= 16 ? "Cómodo para desarrollo web, bases de datos y algunos contenedores."
                    : "Alcanza para aprender y proyectos pequeños; se queda corto con máquinas virtuales.");
                break;
            default: // estudio y oficina
                notes.Add(ram >= 16 ? "Aguanta Office, videollamadas y muchas pestañas a la vez."
                    : "Alcanza para Office, navegar y videollamadas; con muchas pestañas puede ir lento.");
                if (dedicated && CatalogQueryService.Normalize(p.Category) == "laptops")
                    notes.Add("Es un equipo para juegos: suele pesar más y su batería dura menos.");
                break;
        }

        if (p.Details.GetValueOrDefault("Almacenamiento")?.Contains("256 GB") == true) notes.Add("El disco de 256 GB se llena pronto.");
        if (CatalogQueryService.Normalize(p.Brand) == "apple") notes.Add("Usa macOS: confirma que tus programas tengan versión para Mac.");
        return string.Join(" ", notes);
    }

    private static string ForGames(double gpu) => gpu switch
    {
        >= 8 => "Para juegos actuales en 2.5K con calidad alta, y en 4K en muchos títulos.",
        >= 5.5 => "Para juegos actuales en Full HD con calidad alta, y en 2.5K en muchos títulos.",
        >= 4 => "Para juegos actuales en Full HD con calidad media o alta; en los más pesados conviene activar DLSS o FSR.",
        >= 3 => "Va bien con Valorant, Fortnite o GTA V en Full HD; en los juegos más nuevos hay que bajar la calidad.",
        _ => "No tiene potencia para juegos actuales; solo para títulos livianos."
    };

    private static string ForMonitor(Products p, string? use)
    {
        var hz = AssistantEngine.Number(p.Details.GetValueOrDefault("Frecuencia", ""));
        var resolution = p.Details.GetValueOrDefault("Resolución", "");
        var sharp = resolution.Contains("4K") || resolution.Contains("QHD");
        if (use == "gaming" && hz < 100) return $"Con {hz} Hz no es ideal para juegos rápidos.";
        var motion = hz >= 144 ? "Movimiento muy fluido para jugar." : "Pensado para trabajar, estudiar y ver contenido.";
        var detail = p.Details.GetValueOrDefault("Panel", "").Contains("OLED") ? "El panel OLED da negros reales y mucho contraste."
            : sharp ? "Buena nitidez para leer y trabajar con varias ventanas."
            : "En Full HD no exige una gráfica costosa.";
        return $"{motion} {detail}";
    }
}
