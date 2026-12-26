import { existsSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { AnalyzerNotFoundError } from "./errors.js";

const DLL_NAME = "AsTronaut.Analyzer.dll";

export function resolveDotnetAnalyzer(): string {
  const envOverride = process.env.ASTRONAUT_DOTNET_ANALYZER;
  if (envOverride && envOverride.length > 0) {
    if (!existsSync(envOverride)) {
      throw new AnalyzerNotFoundError(envOverride);
    }
    return envOverride;
  }

  // Both candidates are relative to this file, never to the working directory:
  // whatever DLL is found here gets executed.
  const here = dirname(fileURLToPath(import.meta.url));
  const candidates = [
    // Installed npm package: dist/bin.js next to analyzer/.
    resolve(here, "..", "analyzer", DLL_NAME),
    // Repository checkout: packages/parser-bridge/{src,dist}.
    resolve(here, "..", "..", "..", "analyzers", "dotnet", "dist", DLL_NAME),
  ];

  for (const candidate of candidates) {
    if (existsSync(candidate)) return candidate;
  }

  throw new AnalyzerNotFoundError(candidates.join(" or "));
}
