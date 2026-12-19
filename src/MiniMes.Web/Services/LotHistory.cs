using MiniMes.Web.Domain;

namespace MiniMes.Web.Services;

// A lot with all its events, oldest first. An event stores its limits but not the unit, so Units
// gives the unit for each RecipeVersionId. A recipe version never changes (R15), so it is still
// the unit of that time.
public record LotHistory(Lot Lot, Dictionary<int, string> Units);
