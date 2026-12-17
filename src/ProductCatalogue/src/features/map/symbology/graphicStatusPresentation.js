import {
  packageStatusColorConfig,
  statusColorConfig,
} from "../../../shared/config/colorsConfig.js";
import {
  getEncPackageStatusLabel,
  normalizePackageDisplayStatus,
} from "../../dataSources/domain/encPackageStatus.js";
import { packageLifecycleLabel } from "../../dataSources/domain/packageLifecycle.js";
import {
  resolveGraphicSymbolization,
  WORK_UNIT_PACKAGE_STATUS_SYMBOLIZATION,
} from "./correctionSymbolResolver.js";

// A Package's display state belongs to the whole work unit, not its export candidates.
// Use the source's symbolization contract instead of inferring the source from its name.
export function resolveGraphicStatusPresentation(graphic) {
  const isPackage =
    resolveGraphicSymbolization(graphic)?.type === WORK_UNIT_PACKAGE_STATUS_SYMBOLIZATION.type;

  if (isPackage) {
    const observation = graphic?.attributes?.workUnitStatus;
    const status = normalizePackageDisplayStatus(observation?.packageStatus);
    return {
      isPackage: true,
      status,
      label:
        observation?.lifecycleStatus !== undefined
          ? packageLifecycleLabel(observation)
          : getEncPackageStatusLabel(status),
      colors: packageStatusColorConfig[status] ?? null,
    };
  }

  const source = graphic?.layer?.appSourceDefinition;
  const labelField = source?.statusLabelField;
  if (labelField) {
    const header = source.readStatusHeaderColor?.(graphic.attributes);
    // External status domains may provide a header tone without changing their map or picker symbols.
    return {
      isPackage: false,
      status: null,
      label: graphic.attributes?.[labelField],
      colors: header ? { header } : null,
    };
  }

  const status = graphic?.attributes?.status;
  return {
    isPackage: false,
    status,
    label: null,
    colors: statusColorConfig[status] ?? null,
  };
}
