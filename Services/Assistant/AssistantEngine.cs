using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ComputerStore.Models;
using static ComputerStore.Services.CatalogQueryService;

namespace ComputerStore.Services.Assistant;

public record AssistantProduct(
    int Id, string Name, string Brand, decimal Price, string PriceText, string? Image, string Url, bool Available, string Reason, string? Advice);

public record AssistantLink(string Text, string Url);

public class AssistantReply
{
    public string Reply { get; set; } = "";
    public List<AssistantProduct> Products { get; set; } = new();
    public List<string> Chips { get; set; } = new();
    public AssistantLink? Link { get; set; }
    public int CartCount { get; set; }
    /// <summary>Total del equipo cuando los productos forman un PC armado por partes.</summary>
    public string? BundleTotal { get; set; }
    /// <summary>Indica al cliente que puede pedir el comentario del modelo de lenguaje.</summary>
    public bool CanExplain { get; set; }
}

/// <summary>Lo que el asistente recuerda entre mensajes (se guarda en la sesión).</summary>
public class AssistantState
{
    public string? Category { get; set; }
    public string? Component { get; set; }
    public string? Use { get; set; }
    public string? Brand { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    public List<int> Shown { get; set; } = new();
    public bool IsBundle { get; set; }
}

/// <summary>
/// Entiende la petición, consulta el catálogo real y ejecuta las acciones del carrito.
/// Es determinista: productos, precios y stock salen siempre de la base de datos, nunca del modelo.
/// </summary>
public class AssistantEngine
{
    private const string StateKey = "AssistantState";
    private static readonly CultureInfo Co = new("es-CO");

    private readonly CatalogQueryService _catalog;
    private readonly IProductService _products;
    private readonly LittleCarService _cart;
    private readonly IHttpContextAccessor _http;

    public AssistantEngine(CatalogQueryService catalog, IProductService products, LittleCarService cart, IHttpContextAccessor http)
    {
        _catalog = catalog;
        _products = products;
        _cart = cart;
        _http = http;
    }

    public static string Money(decimal value) => "$" + value.ToString("N0", Co);

    public async Task<AssistantReply> HandleAsync(string message)
    {
        var text = Normalize(message);
        var state = LoadState();
        var all = await _catalog.GetAllAsync();

        var reply = await RouteAsync(text, state, all);
        reply.CartCount = _cart.ObtenerCantidadProductos();
        SaveState(state);
        return reply;
    }

    /// <summary>Productos mostrados en el último turno, como contexto para el modelo de lenguaje.</summary>
    public async Task<List<Products>> GetShownProductsAsync()
    {
        var ids = LoadState().Shown;
        var all = await _catalog.GetAllAsync();
        return ids.Select(id => all.FirstOrDefault(p => p.Id == id)).OfType<Products>().ToList();
    }

    /// <summary>Uso que busca el cliente (juegos, estudio...), si ya lo dijo.</summary>
    public string? CurrentUse => LoadState().Use;

    private async Task<AssistantReply> RouteAsync(string text, AssistantState state, IReadOnlyList<Products> all)
    {
        if (Has(text, @"\b(empezar de nuevo|reiniciar|nueva busqueda|otra cosa)\b"))
        {
            Reset(state);
            return Greeting("Listo, empecemos de nuevo. ¿Qué estás buscando?");
        }

        // --- Carrito y compra
        if (Has(text, @"\b(quita|quitar|quitalo|elimina|eliminar|saca|sacar|borra)\b")) return RemoveFromCart(text);
        if (Has(text, @"\b(pagar|finalizar|checkout|terminar (la|mi) compra|como compro|quiero comprar ya)\b") && !Has(text, @"\b(puedo|medios|metodos|formas|cuotas|credito)\b"))
            return Checkout();
        if (Has(text, @"\b(ver|mostrar|muestrame|que hay en|que llevo|cuanto llevo|mi) .{0,12}(carrito|llevo)\b|^carrito$|\bque llevo\b")) return ShowCart(state);
        if (IsAddRequest(text)) return await AddToCartAsync(text, state, all);

        // --- Preguntas sobre la tienda
        if (Faq(text) is { } faq) return faq;

        if (Has(text, @"\b(compar\w*|diferencias?|versus|vs|cual (es|seria) mejor|cual me (conviene|recomiendas))\b"))
        {
            var comparison = Compare(text, state, all);
            if (comparison != null) return comparison;
        }

        if (Has(text, @"\b(arma|armar|armame|ensambla|ensamblar|por partes)\b")) return BuildPc(text, state, all);

        if (Has(text, @"^(hola|buenas|buenos dias|buenas tardes|buenas noches|hey|holi|que tal)\b") && text.Split(' ').Length <= 4)
            return Greeting("¡Hola! Soy Hipo, el asesor de la tienda. Cuéntame para qué lo necesitas y cuánto quieres gastar.");
        if (Has(text, @"^(gracias|muchas gracias|listo|ok|vale|perfecto)\b") && text.Split(' ').Length <= 4)
            return new AssistantReply { Reply = "Con gusto. Si quieres seguir mirando, aquí estoy.", Chips = { "Ver mi carrito", "Nueva búsqueda" } };

        return Search(text, state, all);
    }

    // ------------------------------------------------------------------ búsqueda

    private AssistantReply Search(string text, AssistantState state, IReadOnlyList<Products> all)
    {
        var (category, component) = DetectCategory(text);
        var missing = MissingBrand(text, all);
        if (missing != null)
        {
            Reset(state);
            var chip = category switch { "monitores" => "Monitor", "perifericos" => "Periféricos", "componentes" => "Componentes", _ => "Portátiles para estudiar" };
            return new AssistantReply
            {
                Reply = $"No tenemos {missing} en el catálogo ahora. Puedo mostrarte alternativas de otras marcas, o pregunta por WhatsApp si te lo pueden conseguir.",
                Chips = new List<string> { chip, "Portátiles para jugar" },
                Link = WhatsApp
            };
        }
        var use = DetectUse(text);
        var brand = DetectBrand(text, all);
        var (min, max) = ParseBudget(text);
        var tokens = ModelTokens(text);
        var cheaper = Has(text, @"\b(mas (barato|barata|baratos|baratas|economico|economica|economicos)|menos caro|muy caro|algo menor)\b");
        var pricier = Has(text, @"\b(mejor(es)?|mas potente|mas potentes|gama alta|superior)\b") && category == null && use == null && state.Shown.Count > 0;

        var nothingNew = category == null && component == null && use == null && brand == null
                         && min == null && max == null && tokens.Count == 0;

        if (nothingNew && !cheaper && !pricier)
            return Greeting("No estoy seguro de haberte entendido. Puedo ayudarte a elegir portátiles, PC, monitores, componentes y accesorios. ¿Para qué lo necesitas?");

        // Una categoría nueva empieza otra búsqueda; lo demás refina la anterior.
        if (category != null || component != null)
        {
            var useBefore = state.Use;
            var changed = category != state.Category || component != state.Component;
            if (changed) Reset(state);
            state.Category = category;
            state.Component = component;
            if (changed && component == null) state.Use = useBefore;
        }
        else if (tokens.Count > 0)
        {
            Reset(state); // Buscan un modelo concreto.
        }
        state.IsBundle = false;
        if (use != null) state.Use = use;
        if (brand != null) state.Brand = brand;
        if (min != null || max != null) { state.Min = min; state.Max = max; }

        var shownBefore = state.Shown.Select(id => all.FirstOrDefault(p => p.Id == id)).OfType<Products>().ToList();
        if (cheaper && shownBefore.Count > 0) { state.Max = shownBefore.Min(p => p.Price) - 1; state.Min = null; }
        if (pricier && shownBefore.Count > 0) { state.Min = shownBefore.Max(p => p.Price) + 1; state.Max = max; }

        var needsRam = Regex.Match(text, @"(\d{1,3})\s*(gb|gigas?)\s*(de\s*)?(ram|memoria)");
        IEnumerable<Products> pool = all.Where(IsAvailable);
        if (state.Component != null) pool = pool.Where(p => Normalize(p.Component) == state.Component);
        else if (state.Category == "pc") pool = pool.Where(p => Normalize(p.Category) is "laptops" or "computadores");
        else if (state.Category != null) pool = pool.Where(p => Normalize(p.Category) == state.Category);
        else if (state.Use != null && tokens.Count == 0) pool = pool.Where(p => Normalize(p.Category) is "laptops" or "computadores");

        if (state.Brand != null) pool = pool.Where(p => Brands(p).Any(b => Normalize(b) == state.Brand));
        if (needsRam.Success && state.Component == null)
        {
            var gb = int.Parse(needsRam.Groups[1].Value);
            pool = pool.Where(p => RamGb(p) >= gb);
        }
        if (tokens.Count > 0) pool = pool.Where(p => tokens.All(t => Squash(SearchText(p)).Contains(t)));
        if (state.Use == "gaming" && state.Component == null && state.Category is null or "pc" or "laptops" or "computadores" && tokens.Count == 0)
            pool = pool.Where(p => GpuTier(p) >= 3);

        var candidates = pool.ToList();
        var inBudget = candidates.Where(p => (state.Max == null || p.Price <= state.Max) && (state.Min == null || p.Price >= state.Min)).ToList();

        if (candidates.Count == 0)
        {
            state.Shown.Clear();
            state.Brand = null;
            return new AssistantReply
            {
                Reply = "Ahora mismo no tengo un producto disponible con esas características. Puedo buscarte una alternativa, o si es un modelo puntual nuestro equipo te confirma si puede conseguirlo.",
                Chips = { "Portátiles para jugar", "Portátiles para estudiar", "Tarjetas de video" },
                Link = WhatsApp
            };
        }

        if (inBudget.Count == 0)
        {
            decimal Distance(Products p) => state.Max != null && p.Price > state.Max ? p.Price - state.Max.Value : (state.Min ?? 0) - p.Price;
            var closest = candidates.OrderBy(Distance).Take(3).OrderBy(p => p.Price).ToList();
            var limit = (state.Min, state.Max) switch
            {
                (not null, not null) => $"entre {Money(state.Min.Value)} y {Money(state.Max.Value)}",
                (null, not null) => $"por {Money(state.Max.Value)} o menos",
                _ => $"desde {Money(state.Min ?? 0)}"
            };
            return Show(state, closest,
                cheaper ? "Lo que te mostré ya es lo más económico disponible en esa línea. Estas son las opciones más cercanas:"
                        : $"No tengo opciones {limit} para lo que buscas. Lo más cercano es:",
                all, "Ver portátiles", "Nueva búsqueda");
        }

        var ranked = Rank(inBudget, state).Take(3).ToList();
        var intro = Intro(state, ranked, inBudget.Count);

        var chips = new List<string>();
        if (state.Use == null && state.Category is "laptops" or "pc" or "computadores") chips.AddRange(new[] { "Para jugar", "Para estudiar", "Para oficina" });
        if (state.Max == null && state.Category is "laptops" or "pc") chips.Add("Hasta 3 millones");
        if (ranked.Count > 1) chips.Add("Compáralos");
        chips.Add("Más barato");
        return Show(state, ranked, intro, all, chips.Take(5).ToArray());
    }

    private static string Intro(AssistantState s, List<Products> ranked, int total)
    {
        var purpose = s.Use switch
        {
            "gaming" => " para jugar",
            "estudio" => " para estudiar",
            "oficina" => " para oficina",
            "creacion" => " para edición y diseño",
            "programacion" => " para programar",
            _ => ""
        };
        var budget = (s.Min, s.Max) switch
        {
            (not null, not null) => $" entre {Money(s.Min.Value)} y {Money(s.Max.Value)}",
            (null, not null) => $" hasta {Money(s.Max.Value)}",
            (not null, null) => $" desde {Money(s.Min.Value)}",
            _ => ""
        };
        if (ranked.Count == 1) return $"Tengo una opción disponible{purpose}{budget}:";
        var lead = purpose != "" || budget != "" ? " " + Recommendation(ranked[0], ranked[1]) : "";
        // Consejo honesto: render y 3D sufren con gráficos integrados.
        var warning = s.Use == "creacion" && ranked.All(p => GpuTier(p) < 3)
            ? " Ojo: son equipos con gráficos integrados. Sirven para 2D y edición ligera; para 3D o render conviene una gráfica dedicada, y eso pide más presupuesto." : "";
        return $"Encontré {total} opciones{purpose}{budget}.{lead}{warning}";
    }

    /// <summary>Explica con datos de la ficha por qué la primera opción va antes que la segunda.</summary>
    public static string Recommendation(Products first, Products second)
    {
        var pros = new List<string>();
        if (GpuTier(first) >= 2 && GpuTier(first) > GpuTier(second)) pros.Add("tiene mejor gráfica");
        if (RamGb(second) > 0 && RamGb(first) > RamGb(second)) pros.Add($"trae {RamGb(first)} GB de RAM frente a {RamGb(second)} GB");
        var difference = first.Price - second.Price;
        if (difference < 0) pros.Add($"cuesta {Money(-difference)} menos");
        if (pros.Count == 0) return "Te recomiendo la primera.";
        return $"Te recomiendo la primera: comparada con la segunda, {string.Join(" y ", pros)}"
               + (difference > 0 ? $", por {Money(difference)} más." : ".");
    }

    private static IEnumerable<Products> Rank(List<Products> items, AssistantState s)
    {
        double maxPrice = (double)items.Max(p => p.Price);
        double Score(Products p)
        {
            double cost = (double)p.Price / maxPrice;
            double ram = Math.Min(RamGb(p), 64) / 16.0;
            return s.Use switch
            {
                // La gráfica manda; la RAM desempata y el precio penaliza poco si hay presupuesto.
                "gaming" => GpuTier(p) * 2 + Math.Min(ram, 2) - cost * (s.Max == null ? 6 : 0.5),
                "creacion" => GpuTier(p) * 1.2 + ram * 1.5 - cost * (s.Max == null ? 5 : 0.5),
                "programacion" => ram * 2 - cost * 2,
                "estudio" or "oficina" => Math.Min(ram, 1) * 2 - cost * 2 + (s.Use == "oficina" && Normalize(p.Component) is "oficina" or "profesional" ? 0.8 : 0),
                _ => s.Max != null ? GpuTier(p) * 0.4 + Math.Min(ram, 2) + cost : -cost
            };
        }
        return items.OrderByDescending(Score).ThenBy(p => p.Price);
    }

    // ------------------------------------------------------------------ comparar

    private AssistantReply? Compare(string text, AssistantState state, IReadOnlyList<Products> all)
    {
        var pick = Referenced(text, state, all);
        if (pick.Count < 2) pick = state.Shown.Select(id => all.FirstOrDefault(p => p.Id == id)).OfType<Products>().Take(3).ToList();
        if (pick.Count < 2) return null;

        var cheapest = pick.MinBy(p => p.Price)!;
        var strongest = pick.MaxBy(p => GpuTier(p) * 2 + RamGb(p) / 16.0)!;
        var lines = new List<string>();
        foreach (var p in pick) lines.Add($"• {p.Name}: {Money(p.Price)}. {Reason(p)}.");
        lines.Add(cheapest.Id == strongest.Id
            ? $"{cheapest.Name} gana en precio y en prestaciones."
            : $"El más económico es {cheapest.Name}. En prestaciones destaca {strongest.Name}, por {Money(strongest.Price - cheapest.Price)} más.");
        var reply = Show(state, pick, string.Join("\n", lines), all, "Agrega el primero", "Agrega el segundo", "Más barato");
        return reply;
    }

    // ------------------------------------------------------------------ armar PC

    private AssistantReply BuildPc(string text, AssistantState state, IReadOnlyList<Products> all)
    {
        var (_, max) = ParseBudget(text);
        Reset(state);
        var parts = all.Where(p => IsAvailable(p) && Normalize(p.Category) == "componentes").ToList();
        List<Products> Of(string component) => parts.Where(p => Normalize(p.Component) == component).OrderBy(p => p.Price).ToList();
        string Detail(Products p, string key) => p.Details.GetValueOrDefault(key, "");

        List<Products>? best = null;
        foreach (var cpu in Of("procesador"))
        {
            var socket = Detail(cpu, "Socket");
            var board = Of("placa base").FirstOrDefault(b => Detail(b, "Socket") == socket);
            if (board == null) continue;
            var ram = Of("memoria ram").FirstOrDefault(r => Detail(r, "Memoria") == Detail(board, "Memoria"));
            var ssd = Of("almacenamiento").FirstOrDefault();
            var cooler = Of("refrigeracion").FirstOrDefault(c => Detail(c, "Socket").Contains(socket));
            var chassis = Of("chasis").FirstOrDefault();
            if (ram == null || ssd == null || cooler == null || chassis == null) continue;

            foreach (var gpu in Of("tarjeta grafica").Where(g => GpuTier(g) >= 3))
            {
                var watts = Number(Detail(gpu, "Fuente recomendada"));
                var psu = Of("fuente de poder").FirstOrDefault(f => Number(Detail(f, "Potencia")) >= watts);
                if (psu == null) continue;
                var build = new List<Products> { cpu, board, ram, gpu, ssd, psu, cooler, chassis };
                var total = build.Sum(p => p.Price);
                if (max == null ? best == null || total < best.Sum(p => p.Price)
                                : total <= max && (best == null || GpuTier(gpu) > GpuTier(best[3])
                                    || GpuTier(gpu) == GpuTier(best[3]) && total < best.Sum(p => p.Price)))
                    best = build;
            }
        }

        if (best == null)
        {
            var cheapest = max != null ? BuildPc("armar pc", new AssistantState(), all) : null;
            return new AssistantReply
            {
                Reply = cheapest?.BundleTotal != null
                    ? $"Con {Money(max!.Value)} no alcanza para un PC completo por partes: el más económico que puedo armar con piezas compatibles cuesta {cheapest.BundleTotal}. ¿Lo vemos, o prefieres un equipo ya listo?"
                    : "Ahora mismo me falta alguna pieza en stock para armar un PC completo. ¿Te muestro equipos listos?",
                Chips = { "Arma un PC gamer", max != null ? $"Portátil para jugar hasta {Money(max.Value)}" : "Portátiles para jugar" }
            };
        }

        var sum = best.Sum(p => p.Price);
        state.IsBundle = true;
        var reply = Show(state, best,
            $"Este PC tiene todas las piezas compatibles entre sí ({Detail(best[0], "Socket")}, {Detail(best[2], "Memoria")}) y una fuente suficiente para la gráfica. Total: {Money(sum)}.",
            all, "Agrega todo al carrito", "Portátiles para jugar", "Nueva búsqueda");
        reply.BundleTotal = Money(sum);
        return reply;
    }

    // ------------------------------------------------------------------ carrito

    private static bool IsAddRequest(string text) =>
        Has(text, @"\b(agrega|agregar|agregalo|agregame|anade|anadir|anadelo|mete|ponlo|pon|me lo llevo|me llevo|lo quiero|la quiero|lo compro|la compro|quiero (comprar )?(el|la) (primer|segund|tercer|cuart)\w*|compro (el|la))\b");

    private async Task<AssistantReply> AddToCartAsync(string text, AssistantState state, IReadOnlyList<Products> all)
    {
        List<Products> pick;
        if (Has(text, @"\b(todo|todos|todas|completo)\b") && state.Shown.Count > 0)
            pick = state.Shown.Select(id => all.FirstOrDefault(p => p.Id == id)).OfType<Products>().ToList();
        else
            pick = Referenced(text, state, all);

        if (pick.Count == 0 && state.Shown.Count == 1)
            pick = all.Where(p => p.Id == state.Shown[0]).ToList();

        if (pick.Count == 0)
        {
            if (state.Shown.Count > 1)
                return new AssistantReply
                {
                    Reply = "¿Cuál agrego? Dime el número o toca «Agregar» en el producto.",
                    Chips = { "Agrega el primero", "Agrega el segundo" }
                };
            var search = Search(text, state, all);
            if (search.Products.Count != 1)
            {
                if (search.Products.Count > 1) search.Reply = "Esto es lo que encontré. Dime cuál agrego al carrito.";
                return search;
            }
            pick = all.Where(p => p.Id == search.Products[0].Id).ToList(); // Solo uno coincide con lo que pidió.
        }

        var added = new List<string>();
        var problems = new List<string>();
        var inCart = _cart.ObtenerCarrito().Select(p => p.Id).ToHashSet();
        foreach (var candidate in pick)
        {
            // Precio y stock se leen de nuevo de la base de datos.
            var product = await _products.GetProductByIdAsync(candidate.Id);
            if (product == null || !IsAvailable(product)) problems.Add($"{candidate.Name} se agotó.");
            else if (inCart.Contains(product.Id)) problems.Add($"{product.Name} ya estaba en tu carrito.");
            else { _cart.AgregarAlCarrito(product); added.Add(product.Name); }
        }

        var total = _cart.ObtenerTotal();
        var reply = added.Count switch
        {
            0 => "",
            1 => $"Agregué {added[0]} a tu carrito. ",
            _ => $"Agregué {added.Count} productos a tu carrito. "
        } + string.Join(" ", problems);
        return new AssistantReply
        {
            Reply = $"{reply.Trim()} Llevas {Money(total)}.",
            Chips = { "Ver mi carrito", "Seguir mirando portátiles", "Mouse", "Monitor" },
            Link = new AssistantLink("Ir al carrito", "/LittleCar")
        };
    }

    private AssistantReply RemoveFromCart(string text)
    {
        var cart = _cart.ObtenerCarrito();
        if (cart.Count == 0) return new AssistantReply { Reply = "Tu carrito está vacío.", Chips = { "Portátiles para estudiar", "Monitor" } };
        if (Has(text, @"\b(todo|todos|vaciar)\b"))
            return new AssistantReply { Reply = "Puedes vaciarlo completo desde el carrito, así confirmas antes de borrar.", Link = new AssistantLink("Ir al carrito", "/LittleCar") };

        var state = new AssistantState { Shown = cart.Select(p => p.Id).ToList() };
        var pick = Referenced(text, state, cart);
        if (pick.Count == 0 && cart.Count == 1) pick = cart;
        if (pick.Count != 1)
            return new AssistantReply { Reply = "¿Cuál quito?\n" + string.Join("\n", cart.Select((p, i) => $"{i + 1}. {p.Name}")), Chips = { "Quita el primero", "Ver mi carrito" } };

        _cart.EliminarDelCarrito(pick[0].Id);
        return _cart.ObtenerCantidadProductos() == 0
            ? new AssistantReply { Reply = $"Quité {pick[0].Name}. Tu carrito quedó vacío.", Chips = { "Portátiles para estudiar", "Portátiles para jugar", "Monitor" } }
            : new AssistantReply { Reply = $"Quité {pick[0].Name}. Tu total ahora es {Money(_cart.ObtenerTotal())}.", Chips = { "Ver mi carrito", "Finalizar compra" } };
    }

    private AssistantReply ShowCart(AssistantState state)
    {
        var cart = _cart.ObtenerCarrito();
        if (cart.Count == 0) return new AssistantReply { Reply = "Tu carrito está vacío. ¿Qué te gustaría buscar?", Chips = { "Portátiles para estudiar", "Portátiles para jugar", "Monitor" } };
        return new AssistantReply
        {
            Reply = $"Llevas {cart.Count} {(cart.Count == 1 ? "producto" : "productos")}:\n"
                    + string.Join("\n", cart.Select(p => $"• {p.Name}: {Money(p.Price)}"))
                    + $"\nTotal: {Money(_cart.ObtenerTotal())}.",
            Chips = { "Finalizar compra", "Quitar un producto" },
            Link = new AssistantLink("Ir al carrito", "/LittleCar")
        };
    }

    private AssistantReply Checkout()
    {
        if (_cart.ObtenerCantidadProductos() == 0)
            return new AssistantReply { Reply = "Primero agreguemos algo a tu carrito. ¿Qué necesitas?", Chips = { "Portátiles para estudiar", "Portátiles para jugar", "Arma un PC gamer" } };
        var signedIn = _http.HttpContext?.User.Identity?.IsAuthenticated == true;
        return new AssistantReply
        {
            Reply = $"Tu total es {Money(_cart.ObtenerTotal())}. " + (signedIn
                ? "En la siguiente página eliges el medio de pago y confirmas."
                : "Inicia sesión para elegir el medio de pago y confirmar; tu carrito se conserva."),
            Link = signedIn ? new AssistantLink("Ir a pagar", "/Checkout") : new AssistantLink("Iniciar sesión y pagar", "/Account/Login?returnUrl=%2FLittleCar"),
            Chips = { "Ver mi carrito", "Medios de pago" }
        };
    }

    // ------------------------------------------------------------------ preguntas frecuentes

    private static readonly AssistantLink WhatsApp = new("Escribir por WhatsApp", "https://wa.me/573237684390");

    private static AssistantReply? Faq(string text)
    {
        if (Has(text, @"\b(medios? de pago|metodos? de pago|formas? de pago|nequi|pse|efecty|tarjeta de credito|cuotas|puedo pagar)\b"))
            return new AssistantReply { Reply = "Puedes pagar con tarjeta, PSE, Nequi (hasta $2.000.000) o Efecty (hasta $1.000.000) a través de PayU.", Chips = { "Ver mi carrito", "Portátiles para estudiar" } };
        if (Has(text, @"\b(donde esta mi (pedido|envio|compra)|estado de mi (pedido|envio)|rastrear|seguimiento|mi pedido)\b"))
            return new AssistantReply { Reply = "Con tu sesión iniciada puedes ver el estado y la guía de cada pedido.", Link = new AssistantLink("Ver mis envíos", "/Envios") };
        if (Has(text, @"\b(envio|envios|domicilio|despacho|despachan|entrega|entregan)\b"))
            return new AssistantReply { Reply = "Hacemos envíos y ahora mismo son gratis. Después de pagar sigues la guía desde «Mis envíos».", Link = new AssistantLink("Ver el carrito", "/LittleCar") };
        if (Has(text, @"\b(horario|horarios|abren|cierran|direccion|ubicacion|ubicados|donde (estan|quedan)|tienda fisica)\b"))
            return new AssistantReply { Reply = "Estamos en la Cra. 15 #78-33, Bogotá. Atendemos de lunes a sábado de 9:00 a. m. a 7:00 p. m.", Link = new AssistantLink("Ver el mapa", "/Place") };
        if (Has(text, @"\b(garantia|devolucion|devoluciones|devolver|reembolso)\b"))
            return new AssistantReply { Reply = "Cada producto indica su garantía en la ficha técnica. Las condiciones de garantía y devoluciones están en nuestras políticas.", Link = new AssistantLink("Leer políticas", "/Privacy") };
        if (Has(text, @"\b(reparar|reparacion|arreglar|mantenimiento|soporte tecnico|se dano|no prende|no enciende)\b"))
            return new AssistantReply { Reply = "Para eso tenemos servicio técnico. Déjanos los datos del equipo y te contactamos.", Link = new AssistantLink("Solicitar soporte", "/Support") };
        if (Has(text, @"\b(asesor|humano|persona|whatsapp|telefono|llamar|contacto)\b"))
            return new AssistantReply { Reply = "Claro, puedes hablar con una persona del equipo por WhatsApp: +57 323 768 4390.", Link = WhatsApp };
        return null;
    }

    private static AssistantReply Greeting(string text) => new()
    {
        Reply = text,
        Chips = { "Portátil para estudiar", "Portátil para jugar hasta 4 millones", "Arma un PC gamer", "Monitor" }
    };

    // ------------------------------------------------------------------ comprensión del texto

    private static bool Has(string text, string pattern) => Regex.IsMatch(text, pattern, RegexOptions.CultureInvariant);

    private static readonly (string Pattern, string Category, string? Component)[] CategoryRules =
    {
        (@"\b(portatil|portatiles|laptop|laptops|notebook|mac|macbooks?|computador portatil)\b", "laptops", null),
        (@"\b(todo en uno|all in one|computador(a)? de mesa|(pc|computador(a)?|equipo) de escritorio|mini pc|torre)\b", "computadores", null),
        (@"\b(monitor|monitores|pantalla|pantallas)\b", "monitores", null),
        (@"\b(mouse|raton|mouses)\b", "perifericos", "mouse"),
        (@"\b(teclado|teclados)\b", "perifericos", "teclado"),
        (@"\b(diadema|diademas|audifono|audifonos|headset|auriculares)\b", "perifericos", "diadema"),
        (@"\b(camara|camaras|webcam)\b", "perifericos", "camara web"),
        (@"\b(parlante|parlantes|altavoces)\b", "perifericos", "parlantes"),
        (@"\b(periferico|perifericos)\b", "perifericos", null),
        (@"\b(silla|sillas)\b", "accesorios", "silla"),
        (@"\b(router|repetidor)\b", "accesorios", "red"),
        (@"\b(hub|adaptador)\b", "accesorios", "adaptador"),
        (@"\b(accesorio|accesorios)\b", "accesorios", null),
        (@"\b(tarjetas? (de video|grafica|graficas)|graficas?|gpu|rtx|gtx|radeon|geforce|rx \d{4})\b", "componentes", "tarjeta grafica"),
        (@"\b(board|boards|placa base|placas base|motherboard|tarjeta madre|mainboard)\b", "componentes", "placa base"),
        (@"\b(ssd|disco|discos|almacenamiento|nvme)\b", "componentes", "almacenamiento"),
        (@"\b(memoria ram|memorias ram|memoria|ram|ddr4|ddr5)\b", "componentes", "memoria ram"),
        (@"\b(procesador|procesadores|cpu|ryzen|core ultra)\b", "componentes", "procesador"),
        (@"\b(fuente|fuentes)( de poder)?\b", "componentes", "fuente de poder"),
        (@"\b(chasis|gabinete|caja)\b", "componentes", "chasis"),
        (@"\b(refrigeracion|disipador|cooler)\b", "componentes", "refrigeracion"),
        (@"\b(componente|componentes|repuestos)\b", "componentes", null),
        (@"\b(pc|computador|computadora|computadores|computadoras|equipo|equipos)\b", "pc", null),
    };

    public static (string? Category, string? Component) DetectCategory(string text)
    {
        foreach (var (pattern, category, component) in CategoryRules)
            if (Has(text, pattern)) return (category, component);
        return (null, null);
    }

    public static string? DetectUse(string text)
    {
        if (Has(text, @"\b(jugar|juego|juegos|gamer|gaming|videojuegos|fortnite|valorant|gta|warzone|minecraft|lol|cyberpunk)\b")) return "gaming";
        if (Has(text, @"\b(editar|edicion|diseno|disenar|render|renderizar|photoshop|premiere|after effects|autocad|blender|3d|arquitectura|streaming)\b")) return "creacion";
        if (Has(text, @"\b(programar|programacion|desarrollo|desarrollador|codigo|docker|maquinas virtuales|ingenieria de sistemas)\b")) return "programacion";
        if (Has(text, @"\b(estudiar|estudio|estudiante|universidad|colegio|tareas|clases|hijo|hija)\b")) return "estudio";
        if (Has(text, @"\b(oficina|trabajo|trabajar|excel|word|office|contabilidad|empresa|negocio)\b")) return "oficina";
        return null;
    }

    private static string? DetectBrand(string text, IReadOnlyList<Products> all) =>
        Has(text, @"\b(mac|macbooks?)\b") ? "apple" : all.SelectMany(Brands).Select(Normalize).Distinct()
            // En "tarjeta nvidia rtx" la marca no aporta más que el modelo.
            .FirstOrDefault(b => b.Length > 1 && b != "nvidia" && Has(text, $@"\b{Regex.Escape(b)}\b"));

    private static readonly (string Pattern, string Brand)[] OtherBrands =
    {
        (@"\bimac\b", "iMac"), (@"\bipad\b", "iPad"), (@"\biphone\b", "iPhone"), (@"\bacer\b", "Acer"), (@"\bhuawei\b", "Huawei"), (@"\bxiaomi\b", "Xiaomi"),
        (@"\b(alienware)\b", "Alienware"), (@"\bcorsair\b", "Corsair"), (@"\b(steelseries)\b", "SteelSeries"), (@"\bgigabyte\b", "Gigabyte"),
        (@"\b(play ?station|ps[45])\b", "PlayStation"), (@"\bxbox\b", "Xbox"), (@"\bnintendo\b", "Nintendo")
    };

    /// <summary>Marca conocida que pidieron y que hoy no existe en el catálogo.</summary>
    private static string? MissingBrand(string text, IReadOnlyList<Products> all) =>
        OtherBrands.Where(b => Has(text, b.Pattern) && !all.Any(p => Has(Normalize(p.Brand + " " + p.Name), b.Pattern))).Select(b => b.Brand).FirstOrDefault();

    /// <summary>Palabras con número que identifican un modelo: "rtx 5060", "ryzen 9", "g502", "b850m", "7900x".</summary>
    public static List<string> ModelTokens(string text)
    {
        var tokens = new List<string>();
        foreach (Match m in Regex.Matches(text, @"\b(rtx|gtx|rx|gt)\s*(\d{3,4})(\s*(ti|xt))?\b"))
            tokens.Add(Squash(m.Value));
        foreach (Match m in Regex.Matches(text, @"\b(ryzen \d|core ultra \d|i[3579]|[a-z]{1,4}\d{3,4}[a-z]{0,2}|\d{4}x3?d?|am[45]|lga\d{4}|ddr[45]|oled|4k)\b"))
            if (!tokens.Any(t => t.Contains(Squash(m.Value)))) tokens.Add(Squash(m.Value));
        return tokens;
    }

    private static string Squash(string text) => text.Replace(" ", "").Replace("-", "");

    private static readonly Dictionary<string, int> NumberWords = new()
    {
        ["un"] = 1, ["uno"] = 1, ["dos"] = 2, ["tres"] = 3, ["cuatro"] = 4, ["cinco"] = 5, ["seis"] = 6,
        ["siete"] = 7, ["ocho"] = 8, ["nueve"] = 9, ["diez"] = 10, ["doce"] = 12, ["quince"] = 15, ["veinte"] = 20
    };

    /// <summary>Interpreta "4 millones y medio", "3.500.000", "800 mil", "entre 2 y 3 millones", "más de 5M".</summary>
    public static (decimal? Min, decimal? Max) ParseBudget(string text)
    {
        foreach (var (word, value) in NumberWords)
            text = Regex.Replace(text, $@"\b{word}\b(?=(\s+y\s+\w+)?\s+(millon|millones|palos?)\b)", value.ToString());
        text = Regex.Replace(text, @"\bmedio millon\b", "500 mil");

        const string amount = @"\$?\s*(\d+(?:[.,']\d+)*)\s*(millones|millon|palos|palo|mill|mil|m|k)?\b(\s+y\s+medio)?";
        var range = Regex.Match(text, $@"\bentre\s+{amount}\s+y\s+{amount}");
        if (range.Success)
        {
            var unit = range.Groups[2].Success ? range.Groups[2].Value : range.Groups[5].Value;
            var a = Amount(range.Groups[1].Value, unit, range.Groups[3].Success);
            var b = Amount(range.Groups[4].Value, range.Groups[5].Value, range.Groups[6].Success);
            if (a != null && b != null) return (Math.Min(a.Value, b.Value), Math.Max(a.Value, b.Value));
        }

        foreach (Match m in Regex.Matches(text, amount))
        {
            var value = Amount(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Success);
            if (value == null) continue;
            var before = text[..m.Index];
            return Regex.IsMatch(before, @"\b(mas de|desde|minimo|superior a|arriba de)\s*$") ? (value, null) : (null, value);
        }
        return (null, null);
    }

    private static decimal? Amount(string digits, string unit, bool half)
    {
        var grouped = Regex.IsMatch(digits, @"^\d{1,3}([.,']\d{3})+$");
        var clean = grouped ? Regex.Replace(digits, "[.,']", "") : digits.Replace(',', '.').Replace("'", "");
        if (!decimal.TryParse(clean, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)) return null;
        decimal factor = unit switch
        {
            "millones" or "millon" or "palos" or "palo" or "mill" or "m" => 1_000_000,
            "mil" or "k" => 1_000,
            _ => 1
        };
        if (grouped && n >= 100_000) factor = 1;
        if (half) n += 0.5m;
        if (n > 1_000_000_000m) return null;
        var value = n * factor;
        // Sin unidad, un número pequeño es un modelo o una medida ("rtx 5060", "27 pulgadas"), no un presupuesto.
        return value >= 30_000 && value <= 500_000_000 ? value : null;
    }

    private static readonly string[] Ordinals = { "primer", "segund", "tercer", "cuart", "quint" };

    /// <summary>Resuelve "el primero", "el 2" o el nombre de un producto a productos concretos.</summary>
    private static List<Products> Referenced(string text, AssistantState state, IReadOnlyList<Products> all)
    {
        var shown = state.Shown.Select(id => all.FirstOrDefault(p => p.Id == id)).OfType<Products>().ToList();
        var pick = new List<Products>();
        for (var i = 0; i < Ordinals.Length && i < shown.Count; i++)
            if (Has(text, $@"\b{Ordinals[i]}(o|a|os|as)?\b") || Has(text, $@"\b(el|la|numero|opcion|producto) {i + 1}\b")) pick.Add(shown[i]);
        if (Has(text, @"\bultim[oa]\b") && shown.Count > 0) pick.Add(shown[^1]);
        if (pick.Count > 0) return pick.Distinct().ToList();

        // Por nombre: primero entre lo mostrado y luego en todo el catálogo, solo si no hay empate.
        var words = Regex.Split(text, @"[^a-z0-9]+").Where(w => w.Length > 1 && !StopWords.Contains(w)).Distinct().ToList();
        if (words.Count == 0) return pick;
        foreach (var source in new[] { shown, all.ToList() })
        {
            var scored = source.Select(p => (Product: p, Hits: words.Count(w => Regex.Split(Normalize(p.Name + " " + p.Brand), @"[^a-z0-9]+").Contains(w))))
                .Where(x => x.Hits > 0).OrderByDescending(x => x.Hits).ToList();
            if (scored.Count == 0) continue;
            var top = scored.Where(x => x.Hits == scored[0].Hits).ToList();
            if (top.Count == 1 && (source == shown || top[0].Hits >= 2)) return new List<Products> { top[0].Product };
        }
        return pick;
    }

    private static readonly HashSet<string> StopWords = new()
    {
        "el", "la", "los", "las", "un", "una", "de", "del", "al", "mi", "me", "lo", "en", "por", "con", "para", "que", "favor", "carrito",
        "agrega", "agregar", "agregalo", "agregame", "anade", "anadir", "pon", "mete", "quiero", "comprar", "compro", "llevo", "quita",
        "quitar", "elimina", "eliminar", "saca", "borra", "compara", "comparar", "producto", "gracias", "tarjeta", "video", "portatil", "gamer"
    };

    // ------------------------------------------------------------------ fichas

    public static double GpuTier(Products p)
    {
        var gpu = Normalize(p.Details.GetValueOrDefault("Tarjeta Gráfica") ?? p.Details.GetValueOrDefault("GPU") ?? "");
        (string Key, double Tier)[] tiers =
        {
            ("5090", 10), ("5080", 9), ("5070 ti", 8.5), ("5070", 8), ("9070", 8), ("5060 ti", 7), ("9060 xt", 6.6), ("5060", 6),
            ("4070", 7), ("4060", 5.5), ("5050", 5), ("4050", 4.5), ("3060", 4.5), ("3050", 3), ("2050", 2), ("710", 0.2)
        };
        var tier = tiers.FirstOrDefault(t => gpu.Contains(t.Key)).Tier;
        if (gpu.Contains("9060 xt") && gpu.Contains("16 gb")) tier += 0.3;
        return tier > 0 ? tier : gpu == "" ? 0 : 1;
    }

    public static int RamGb(Products p)
    {
        var m = Regex.Match(p.Details.GetValueOrDefault("RAM") ?? p.Details.GetValueOrDefault("Capacidad") ?? "", @"(\d+)\s*GB");
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    public static int Number(string text)
    {
        var m = Regex.Match(text, @"\d+");
        return m.Success ? int.Parse(m.Value) : 0;
    }

    private static readonly string[] ReasonKeys =
    {
        "Tarjeta Gráfica", "GPU", "Procesador", "RAM", "Almacenamiento", "Pantalla", "Resolución", "Frecuencia", "Panel", "Socket",
        "Capacidad", "Velocidad", "Potencia", "Núcleos / Hilos", "Memoria", "DPI", "Switch", "Layout", "Conectividad", "Radiador", "Formato", "Material"
    };

    public static string Reason(Products p) =>
        string.Join(" · ", ReasonKeys
            .Select(k => (Key: k, Value: p.Details.GetValueOrDefault(k)))
            // Un texto largo es un párrafo heredado de una ficha antigua, no un dato para el resumen.
            .Where(d => !string.IsNullOrWhiteSpace(d.Value) && d.Value.Length <= 60)
            .Take(3)
            .Select(d => d.Key switch
            {
                "DPI" => d.Value + " DPI",
                "Núcleos / Hilos" => d.Value + " núcleos/hilos",
                _ => d.Value
            }));

    private AssistantReply Show(AssistantState state, List<Products> products, string text, IReadOnlyList<Products> all, params string[] chips)
    {
        state.Shown = products.Select(p => p.Id).ToList();
        return new AssistantReply
        {
            Reply = text,
            Products = products.Select(p => new AssistantProduct(
                p.Id, p.Name, p.Brand, p.Price, Money(p.Price), string.IsNullOrEmpty(p.ImageUrl) ? null : p.ImageUrl,
                $"/Product/{p.Id}", IsAvailable(p), Reason(p),
                state.IsBundle ? null : ProductAdvice.For(p, state.Use))).ToList(),
            Chips = chips.ToList(),
            CanExplain = products.Count > 1
        };
    }

    // ------------------------------------------------------------------ estado

    private static void Reset(AssistantState s)
    {
        s.Category = s.Component = s.Use = s.Brand = null;
        s.Min = s.Max = null;
        s.Shown = new List<int>();
        s.IsBundle = false;
    }

    private AssistantState LoadState()
    {
        var json = _http.HttpContext?.Session.GetString(StateKey);
        return json == null ? new AssistantState() : JsonSerializer.Deserialize<AssistantState>(json) ?? new AssistantState();
    }

    private void SaveState(AssistantState state) =>
        _http.HttpContext?.Session.SetString(StateKey, JsonSerializer.Serialize(state));
}
