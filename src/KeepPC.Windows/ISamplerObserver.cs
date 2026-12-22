namespace KeepPC.Windows;

// The probe receives timings from the sampling thread without access to process names or arguments.
internal interface ISamplerObserver
{
    public void Begin(SamplerStage stage);
    public void ProcessQuery(TimeSpan elapsed);
    public void ProcessParse(int bytes, TimeSpan elapsed);
    public void ProcessorTemperature(TimeSpan elapsed);
    public void GraphicsAdapter(TimeSpan elapsed);
    public void DiskTemperature(DiskTiming timing);
}

internal readonly record struct DiskTiming(uint Number, double OpenMs, double? QueryMs, double? CloseMs, int Error, bool Available);
