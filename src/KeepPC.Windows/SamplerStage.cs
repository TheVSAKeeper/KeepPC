namespace KeepPC.Windows;

// The optional observer sees boundaries on the sampler thread, never the contents of a sample.
internal enum SamplerStage
{
    None = 0,
    Counters = 1,
    NetworkEvents = 2,
    ProcessSnapshot = 3,
    Devices = 4,
    Traffic = 5,
    Graphics = 6,
    Processes = 7,
    Memory = 8,
    Processor = 9,
    Disks = 10
}
