import assert from "node:assert/strict";
import test from "node:test";
import { createMainMapProductNavigation } from "./mainMapProductNavigation.js";
import { bindOverlapPicker } from "./overlapPicker.js";

test("map clicks and direct-selection keyboard actions retire pending Product search navigation", async () => {
  const handlers = new Map();
  let popupCloses = 0;
  const view = {
    popup: {
      close() {
        popupCloses += 1;
      },
    },
    on(name, callback) {
      handlers.set(name, callback);
      return {
        remove() {
          handlers.delete(name);
        },
      };
    },
  };

  const navigation = createMainMapProductNavigation({ view });
  const cleanup = bindOverlapPicker(view, { navigation });

  try {
    const search = navigation.begin("search");
    await handlers.get("click")({ mapPoint: {} });
    assert.equal(search.isCurrent(), false);
    assert.equal(popupCloses, 1);

    const locate = navigation.begin("collection");
    handlers.get("key-down")({ key: "Enter", native: { ctrlKey: true } });
    assert.equal(locate.isCurrent(), false);
    const nextSearch = navigation.begin("search");
    handlers.get("key-down")({ key: "Escape", native: { ctrlKey: false } });
    assert.equal(nextSearch.isCurrent(), true);
  } finally {
    cleanup();
  }

  assert.equal(handlers.size, 0);
});
