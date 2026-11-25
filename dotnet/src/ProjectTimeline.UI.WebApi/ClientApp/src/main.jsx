import React from "react";
import { createRoot } from "react-dom/client";
import App from "./App.jsx";
import "./styles.css";

// Mount the application into the single root declared by index.html.
createRoot(document.getElementById("root")).render(<App />);
