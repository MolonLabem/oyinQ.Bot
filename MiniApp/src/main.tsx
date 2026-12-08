import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./app/App";
import "./app/styles.css";
import { telegram } from "./telegram/webApp";
import { ToastViewport } from "./components/Ui";
import { observeVisibleViewport } from "./app/visibleViewport";

telegram.initialize();
observeVisibleViewport();
createRoot(document.getElementById("root")!).render(<StrictMode><App /><ToastViewport /></StrictMode>);
