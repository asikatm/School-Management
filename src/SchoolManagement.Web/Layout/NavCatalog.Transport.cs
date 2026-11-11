using MudBlazor;
using P = SchoolManagement.Domain.Identity.Permissions;

namespace SchoolManagement.Web.Layout;

public static partial class NavCatalog
{
    public static NavGroup Transport { get; } = new("Transport", Icons.Material.Filled.DirectionsBus,
    [
        new NavItem("Live bus map", "transport/live", Icons.Material.Filled.Map, P.Transport.View),
        new NavItem("Driver mode", "transport/driver", Icons.Material.Filled.MyLocation, P.Transport.Operate),
        new NavItem("Boarding scans", "transport/scans", Icons.Material.Filled.QrCodeScanner, P.Transport.Operate, P.Transport.View),
        new NavItem("Student transport", "transport/students", Icons.Material.Filled.AirlineSeatReclineNormal, P.Transport.View),
        new NavItem("Routes & stops", "transport/routes", Icons.Material.Filled.Route, P.Transport.View),
        new NavItem("Vehicles", "transport/vehicles", Icons.Material.Filled.DirectionsBusFilled, P.Transport.View),
        new NavItem("Transport charges", "transport/charges", Icons.Material.Filled.RequestQuote, P.Transport.View),
    ]);
}
