using MiniMes.Web.Domain;

namespace MiniMes.Web.Pages.MasterData;

// The model of the _LimitInputs partial: the input id prefix, and the version whose limits fill the
// inputs (the active version for "New version", null for "Add a step").
public record LimitInputsModel(string Prefix, RecipeVersion? Prefill);
