# Changelog

## Unreleased

- Added always-confirmed `arrange_annotations` to reposition existing tag heads and adjustable linear dimension text in supported views. Preview estimates conflicts with labels, leaders and model geometry; dimension references and defining lines are checked before commit. Results require visual inspection.
- `create_mep_runs` applies the requested round duct diameter, validates duct shape and sizes, and rolls back ducts whose explicit sizes cannot be verified. `get_mep_connectors` now returns dimensionless direction components instead of millimetre-scaled components; origin and dimensions remain in mm.
