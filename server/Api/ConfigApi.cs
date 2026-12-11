using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Klippyface.Server.Services;

namespace Klippyface.Server.Api;

public static class ConfigApi
{
    public static WebApplication MapConfigApi(this WebApplication app)
    {
        var config = app.MapGroup("/api/config");

        // contract: the newest config the firmware reads; firmware before 0.12.0 sends none
        config.MapGet("/node", async (ConfigExportService service, IOptions<JsonOptions> json, string mac, int contract = 1) =>
        {
            if (string.IsNullOrWhiteSpace(mac))
                return Results.BadRequest("MAC address is required");

            var result = await service.ExportNodeConfigAsync(mac.Trim().ToUpperInvariant(), contract);
            if (result is null) return Results.NotFound($"Node with MAC {mac} not found");

            // Sent whole, with its length, not streamed in chunks. The firmware's HTTP client
            // builds a chunked body up piece by piece, and the ESP32 core's String loses its
            // place once that passes 65,535 bytes (a 16-bit length in String::changeBuffer):
            // the node got a config of the right size with scrambled contents and couldn't
            // parse it. Told the length first, it makes room once and reads straight in.
            var body = JsonSerializer.SerializeToUtf8Bytes(result, json.Value.SerializerOptions);
            return Results.Bytes(body, "application/json; charset=utf-8");
        });

        config.MapGet("/library", async (ConfigExportService service) =>
        {
            var result = await service.ExportLibraryAsync();
            return Results.Json(result);
        });

        return app;
    }
}
