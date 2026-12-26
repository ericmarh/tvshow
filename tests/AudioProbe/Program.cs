using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

// Plays a 440 Hz stereo sine into a chosen render endpoint and simultaneously
// measures WASAPI loopback RMS captured from that same endpoint. Used to prove
// that the VB-CABLE virtual speaker can be looped back by TVShow.
int seconds = args.Length > 0 && int.TryParse(args[0], out int s) ? s : 12;
string match = args.Length > 1 ? args[1] : "VB-Audio";
string outputPath = args.Length > 2 ? args[2] : "";

using var enumerator = new MMDeviceEnumerator();
var renderDevices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
    .OrderBy(d => d.FriendlyName).ToList();
Console.WriteLine("Render endpoints:");
foreach (var d in renderDevices) Console.WriteLine("  " + d.FriendlyName);
var matches = renderDevices.Where(d => d.FriendlyName.Contains(match, StringComparison.OrdinalIgnoreCase)).ToList();
var target = matches.FirstOrDefault(d => d.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
    ?? matches.FirstOrDefault();
if (target == null)
{
    Console.Error.WriteLine("No render endpoint matches: " + match);
    return 2;
}

int deviceNumber = -1;
Console.WriteLine("WaveOut devices:");
for (int i = 0; i < WaveOut.DeviceCount; i++)
{
    var caps = WaveOut.GetCapabilities(i);
    Console.WriteLine("  [" + i + "] " + caps.ProductName);
}
if (WaveOut.DeviceCount > 0)
{
    for (int i = 0; i < WaveOut.DeviceCount; i++)
    {
        var caps = WaveOut.GetCapabilities(i);
        if (caps.ProductName.Contains("CABLE", StringComparison.OrdinalIgnoreCase)
            || caps.ProductName.Contains(match, StringComparison.OrdinalIgnoreCase))
        {
            deviceNumber = i;
            break;
        }
    }
    if (deviceNumber < 0) deviceNumber = 0;
}

var tone = new SignalGenerator(48000, 2) { Gain = 0.25, Frequency = 440.0, Type = SignalGeneratorType.Sin };
using var output = new WasapiOut(target, AudioClientShareMode.Shared, false, 100);
output.Init(tone);

long sampleCount = 0;
double sumSquares = 0;
var capture = new WasapiLoopbackCapture(target);
capture.DataAvailable += (_, e) =>
{
    for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
    {
        short v = BitConverter.ToInt16(e.Buffer, i);
        sumSquares += (double)v * v;
        sampleCount++;
    }
};

Console.WriteLine($"Target='{target.FriendlyName}' Output=WASAPI-shared Duration={seconds}s");
capture.StartRecording();
output.Play();
var sw = System.Diagnostics.Stopwatch.StartNew();
while (sw.Elapsed.TotalSeconds < seconds)
{
    Thread.Sleep(250);
}
double rms = sampleCount > 0 ? Math.Sqrt(sumSquares / sampleCount) / 32768.0 : 0;
output.Stop();
capture.StopRecording();
capture.Dispose();
string line = $"loopback: samples={sampleCount} rms={rms:F4} nonSilent={(rms > 0.01)} playbackState={output.PlaybackState}";
Console.WriteLine(line);
if (!string.IsNullOrWhiteSpace(outputPath)) File.WriteAllText(outputPath, line + Environment.NewLine);
return rms > 0.01 ? 0 : 3;
