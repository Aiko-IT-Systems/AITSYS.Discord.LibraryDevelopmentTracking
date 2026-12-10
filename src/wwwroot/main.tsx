import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./activity-app";

const root = document.getElementById("root");

if (!root) throw new Error("Missing React root element.");

createRoot(root).render(<StrictMode><App /></StrictMode>);
