namespace MiniMes.Web.Mcp.Dtos;

// The resource mes://route/BAW-2600A: the product's route, steps in order.
public record RouteDto(
    string ProductCode, string ProductName, string RouteName, int RouteVersion, List<RouteStepDto> Steps)
{
    // Needs the route's Product and what RouteStepDto.From needs for every step.
    public static RouteDto From(Domain.Route route)
    {
        return new RouteDto(
            route.Product.Code, route.Product.Name, route.Name, route.Version,
            route.Steps.OrderBy(s => s.Sequence).Select(RouteStepDto.From).ToList());
    }
}
