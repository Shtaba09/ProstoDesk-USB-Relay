using System;
using System.Collections.Generic;

namespace AbsorberServiceTool
{
    internal sealed class PrinterDevice
    {
        public int Index { get; set; }
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string Profile { get; set; }
        public string Commands { get; set; }
        public string Path { get; set; }
        public bool Supported { get { return !string.IsNullOrWhiteSpace(Profile) && !Profile.Equals("none", StringComparison.OrdinalIgnoreCase); } }
        public override string ToString()
        {
            var name = string.IsNullOrWhiteSpace(Model) ? "Невідомий принтер" : Model;
            return string.Format("[{0}] {1} {2}", Index, Manufacturer ?? "", name).Trim();
        }
    }

    internal sealed class WasteCounter
    {
        public string Name { get; set; }
        public double Percent { get; set; }
        public long Raw { get; set; }
        public string Bytes { get; set; }
        public string Addresses { get; set; }
    }

    internal sealed class CoreResult
    {
        public int ExitCode { get; set; }
        public string StdOut { get; set; }
        public string StdErr { get; set; }
        public string Combined
        {
            get
            {
                if (string.IsNullOrWhiteSpace(StdErr)) return StdOut ?? "";
                if (string.IsNullOrWhiteSpace(StdOut)) return StdErr ?? "";
                return (StdOut ?? "") + Environment.NewLine + (StdErr ?? "");
            }
        }
    }

    internal sealed class PrinterInfo
    {
        public string DevicePath { get; set; }
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string Commands { get; set; }
        public string Profile { get; set; }
        public string Note { get; set; }
        public List<WasteCounter> Counters { get; private set; }
        public PrinterInfo() { Counters = new List<WasteCounter>(); }
    }
}
