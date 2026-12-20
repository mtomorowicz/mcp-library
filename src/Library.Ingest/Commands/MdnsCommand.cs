using System.CommandLine;
using System.Net.Sockets;
using Library.Infrastructure.Mdns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Library.Ingest.Commands;

internal static class MdnsCommand
{
    public static Command Create(IServiceProvider services)
    {
        var command = new Command("mdns", "Stay running and answer to LIBRARY_HOSTNAME on the local network over mDNS, so that http://<name>:8322 works there without DNS. Runs as the library-mdns service on the host's network. Needs no database.");
        command.SetAction(async (_, cancellationToken) =>
        {
            try
            {
                await services.GetRequiredService<MdnsResponder>().RunAsync(cancellationToken);
                return 0;
            }
            catch (OptionsValidationException ex)
            {
                // Not an exit: under restart: unless-stopped that would be a restart loop. A name from your own DNS is a valid .env, with nothing for mDNS to do.
                Console.Error.WriteLine($"Nothing to announce: {string.Join("; ", ex.Failures)}. mDNS announces one label and .local only, such as mcp-library.local. Set LIBRARY_HOSTNAME in .env to such a name, or take docker-compose.mdns.yml out of COMPOSE_FILE. Waiting.");
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
                return 0;
            }
            catch (SocketException ex)
            {
                Console.Error.WriteLine($"Cannot listen for mDNS on UDP port {services.GetRequiredService<IOptions<MdnsOptions>>().Value.Port}: {ex.Message}. The service needs the host's network (network_mode: host), and another program holding the port must allow address reuse, as avahi-daemon does.");
                return 2;
            }
        });
        return command;
    }
}
