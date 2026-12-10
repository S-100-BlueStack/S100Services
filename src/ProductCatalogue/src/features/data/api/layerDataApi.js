import { apiGet } from "../../../shared/api/apiClient.js";

export async function fetchAOI() {
  return await apiGet("products/aoi?layer=ENC", "AOI request failed");
}
