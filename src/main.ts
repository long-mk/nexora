import { mount } from "svelte";
import "./styles/app.css";
import App from "./App.svelte";

// Suppress the WebView2 default right-click context menu (Back/Reload/Inspect/…) across
// the whole app — NEXORA is a desktop companion, not a browser page.
window.addEventListener("contextmenu", (e) => e.preventDefault());

const app = mount(App, {
  target: document.getElementById("app")!,
});

export default app;
