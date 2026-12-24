# CompuHiperMegaRed (ComputerStore)

Tienda en línea de computadores, componentes y accesorios. ASP.NET Core 8 (Razor Pages), PostgreSQL, Identity y pagos con PayU.

## Qué incluye

- Portada, catálogo con filtros y búsqueda, ficha de producto, carrito y pago con PayU (tarjeta, PSE, Efecty, Nequi).
- **Hipo**, un asistente que ayuda a elegir, compara, arma PC compatibles, agrega al carrito y lleva a pagar.
- Cuentas de usuario, seguimiento de envíos, soporte técnico y panel de administración.
- Tema claro y oscuro, y diseño para celular.

## Puesta en marcha

Necesitas el [SDK de .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0) o posterior y PostgreSQL 15 o posterior.

```bash
git clone https://github.com/LuisCW/ComputerStore
cd ComputerStore
```

Crea `appsettings.Development.json`. Git lo ignora: ahí van tus claves y no deben subirse al repositorio.

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Host=localhost;Port=5432;Database=ComputerStoreDB;Username=postgres;Password=TU_CLAVE"
  },
  "Admin": { "Password": "CLAVE_INICIAL_DEL_ADMINISTRADOR" },
  "EmailSettings": { "Password": "CLAVE_DE_APLICACION_DE_GMAIL" }
}
```

```bash
createdb -U postgres ComputerStoreDB
dotnet run
```

Al arrancar, la aplicación aplica las migraciones y, si la base está vacía, carga el catálogo. `Admin:Password` solo se usa para crear el administrador (`admin@computerhipermegared.com`) la primera vez.

En un servidor, usa variables de entorno: `ConnectionStrings__DefaultConnection`, `Admin__Password`, `EmailSettings__Password`. Los scripts `.ps1` leen `SUPABASE_DB_PASSWORD`, `LOCAL_DB_PASSWORD` y `SMTP_PASSWORD`.

## Productos y precios

El catálogo está en `Data/Catalog/catalog.json` y las fotos en `wwwroot/images/products`. Para pasar los cambios a la base de datos:

```bash
dotnet run -- sync-catalog
```

El comando busca cada producto por SKU. Actualiza ficha, precio y foto, y crea los que falten. No borra productos ni cambia el stock de los que ya existen. **Sobrescribe el precio que hayas puesto desde el panel** en los productos del archivo.

Cada producto indica en `priceBasis` de dónde salió su precio:

| Valor | Significado |
|---|---|
| `exacto` | Mismo modelo en una tienda colombiana |
| `equivalente` | Modelo con las mismas características principales |
| `referencia` | Estimado a partir de productos parecidos |
| `sin cambio` | No se encontró evidencia; se conserva el precio anterior |

`priceSource` y `priceDate` guardan la fuente y la fecha. Revisa los precios antes de vender.

## El asistente

`Services/Assistant/AssistantEngine.cs` entiende la petición con reglas y consulta la base de datos. Productos, precios, stock y carrito salen siempre de ahí, así que funciona sin ningún modelo de IA y responde al instante.

Cada computador, monitor y tarjeta gráfica lleva además un consejo según el uso: para qué alcanza y dónde se queda corto. Las reglas están en `Services/Assistant/ProductAdvice.cs`.

De forma opcional, un modelo abierto puede añadir un comentario debajo de los productos. Sirve cualquier servidor compatible con la API de OpenAI. Las frases con cifras que no estén en los datos se descartan.

La opción recomendada es [Cloudflare Workers AI](https://developers.cloudflare.com/workers-ai/platform/pricing/), que regala 10.000 neuronas al día: unos 1.500 a 2.000 comentarios con Gemma 4 26B. En el plan gratis, al agotarse la cuota las peticiones fallan y no se cobran. En ese caso Hipo sigue funcionando sin comentarios y vuelve a intentarlo cada 10 minutos.

```json
"Assistant": {
  "Enabled": true,
  "BaseUrl": "https://api.cloudflare.com/client/v4/accounts/ID_DE_CUENTA/ai/v1",
  "Model": "@cf/google/gemma-4-26b-a4b-it",
  "ApiKey": "TU_TOKEN",
  "DisableThinking": true
}
```

El token va en `appsettings.Development.json` o en la variable `Assistant__ApiKey` del servidor, nunca en el repositorio. El mensaje del cliente se envía al proveedor.

También funcionan [Groq](https://console.groq.com/docs/rate-limits) (100 peticiones al día en el plan gratis, a diciembre de 2026) y [Ollama](https://ollama.com) en un equipo propio.

En un equipo propio sin tarjeta gráfica es lento. Medido en un Ryzen 3 2200U con llama.cpp, por comentario completo: Gemma 4 E2B, de 15 a 26 segundos; Qwen3 1.7B, de 16 a 30; Qwen3.5 2B, de 25 a 39.

## Estructura

```
Data/            Contexto de EF Core, migraciones y catálogo
Models/          Entidades
Pages/           Razor Pages (tienda, cuenta, administración)
Services/        Lógica de negocio, PayU, correo y asistente
wwwroot/         Estilos, scripts y fotos
```

## Pagos

Los pagos apuntan al sandbox de PayU, que no cobra dinero real. Los datos de prueba están en la [documentación de PayU](https://developers.payulatam.com/latam/es/docs/getting-started/test-your-solution.html).

## Contacto

Cra. 15 #78-33, Bogotá. WhatsApp: [+57 323 768 4390](https://wa.me/573237684390). Correo: lugapemu98@gmail.com.

## Equipo de desarrollo

- Michael Betancourt
- Manuela Pardo
- Juan Mendoza
- Luis Peraza
