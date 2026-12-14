using System.ComponentModel.DataAnnotations;

namespace LightSourceMonitor.Models;

public class MeasurementRecord : ITimestampedMeasurement
{
    [Key]
    public long Id { get; set; }
    public int ChannelId { get; set; }
    public DateTime Timestamp { get; set; }
    public double Power { get; set; }
    public double Wavelength { get; set; }
    public bool IsSyncedToTms { get; set; }
}
