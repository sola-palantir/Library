using System.Diagnostics;
using System.Reflection;

// Test-only fixed process fixture. No media, shell, network or reusable dispatch.
if(args is ["peer"])return PeerFixture.Run();
if(args is ["peer-poll",var peerMarker])return PeerFixture.Run(peerMarker);
if(args is ["stop-poll",var stopMarker,var stopMode]&&stopMode is "stop" or "eof" or "malformed" or "cancel")
    return PeerFixture.RawStop(stopMarker,stopMode);
if(args is ["hold"])
{
    Thread.Sleep(TimeSpan.FromMinutes(2));
    return 0;
}
if(args is ["stop"])
    return Console.ReadLine()=="stop"?0:7;
if(args is not ["spawn",var marker])return 8;
var start=new ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=false};
start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
start.ArgumentList.Add("hold");
using var child=Process.Start(start)??throw new InvalidOperationException("Fixture child did not start.");
File.WriteAllText(marker,child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
return 0;
