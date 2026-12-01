using System.Text.Json;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace TBT5Star.Pages
{
    public class TopologyModel(TBT5StarCollector collector) : PageModel
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        public UsbReport Report { get; private set; } = null!;

        /// <summary>The star topology as JSON, for topology.js to lay out and draw.</summary>
        public string TopologyJson { get; private set; } = "null";

        public void OnGet()
        {
            Report = collector.Collect();
            if (Report.Error is null)
            {
                // The default encoder escapes '<', so this is safe inside a <script> block.
                TopologyJson = JsonSerializer.Serialize(UsbTopology.Build(Report, Environment.MachineName), JsonOptions);
            }
        }
    }
}
