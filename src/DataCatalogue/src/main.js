import "@esri/calcite-components/components/calcite-action";
import "@esri/calcite-components/components/calcite-action-bar";
import "@esri/calcite-components/components/calcite-shell";
import "@esri/calcite-components/components/calcite-shell-panel";
import "@esri/calcite-components/components/calcite-panel";
import "@esri/calcite-components/components/calcite-button";
import "@esri/calcite-components/components/calcite-checkbox";
import "@esri/calcite-components/components/calcite-dialog";
import "@esri/calcite-components/components/calcite-icon";
import "@esri/calcite-components/components/calcite-label";
import "@esri/calcite-components/components/calcite-popover";
import "@esri/calcite-components/components/calcite-switch";
import "@esri/calcite-components/components/calcite-tooltip";

import "bootstrap/dist/css/bootstrap.min.css";
import "./styles/main.css";
import "./features/map/basemaps/basemapSelector.css";

import { createApp } from "./app/createApp.js";

const appElement = document.querySelector("#app");

if (!appElement) {
  throw new Error("DataCatalogue could not start because #app was not found.");
}

const app = await createApp(appElement);

if (import.meta.hot) {
  import.meta.hot.dispose(() => {
    app.destroy();
  });
}
