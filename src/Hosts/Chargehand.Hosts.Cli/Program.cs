using Chargehand.Hosts.Cli;
using Chargehand.Kernel;

// The rewrite's CLI host (ADR 0060). Verbs move here from src/Chargehand.Cli as their modules are ported.
if (args is ["--version"])
{
    Console.WriteLine(BuildInfo.Version);
    return 0;
}

if (args is ["land", .. var landArgs])
    return await LandCommand.RunAsync(landArgs);

Console.Error.WriteLine("usage: chargehand --version | chargehand land serve|init|report");
return 2;
