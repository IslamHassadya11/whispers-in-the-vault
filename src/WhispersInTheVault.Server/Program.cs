using WhispersInTheVault.Server;

var app = VaultServer.Build(args);
app.Run();

namespace WhispersInTheVault.Server
{
    public static class VaultServer
    {
        /// <summary>Builds the web app. Tests call this too, to run a real server in-process.</summary>
        public static WebApplication Build(string[] args)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = args,
                // Serve the browser client from the build output, wherever the app is started from.
                WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
            });
            builder.Services.AddSingleton<RoomRegistry>();
            builder.Services.AddHostedService<GameLoop>();

            var app = builder.Build();
            app.UseDefaultFiles();
            app.UseStaticFiles();
            app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

            app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
            app.Map("/ws", async (HttpContext ctx, RoomRegistry rooms) =>
            {
                if (!ctx.WebSockets.IsWebSocketRequest)
                {
                    ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }
                using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
                await SocketHandler.RunAsync(socket, rooms, ctx.RequestAborted);
            });
            return app;
        }
    }
}
