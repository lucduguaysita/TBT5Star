using Microsoft.AspNetCore.Mvc.RazorPages;

namespace TBT5Star.Pages
{
    public class IndexModel(TBT5StarCollector collector) : PageModel
    {
        public UsbReport Report { get; private set; } = null!;

        public void OnGet()
        {
            // The device tree is cheap to walk, so take a fresh snapshot on every visit.
            Report = collector.Collect();
        }

        public IEnumerable<UsbController> ControllersOf(UsbGeneration generation) =>
            Report.Controllers.Where(c => c.Generation == generation);

        public static int CountDevices(IEnumerable<UsbDevice> devices) =>
            devices.Sum(d => (d.Kind is "Root hub" ? 0 : 1) + CountDevices(d.Children));
    }
}
