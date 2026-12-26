// Assembles the publishable npm package in dist-npm/ and packs it into a .tgz.
// The workspace packages are bundled into one CLI file and the .NET analyzer is
// shipped prebuilt, so installing needs neither pnpm nor a build step.
// Run through `pnpm pack:npm`, which compiles the TypeScript first.
import { execFileSync, execSync } from "node:child_process";
import { chmodSync, copyFileSync, mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { build } from "esbuild";

const root = fileURLToPath(new URL("..", import.meta.url));
const out = join(root, "dist-npm");
const readJson = (path) => JSON.parse(readFileSync(join(root, path), "utf8"));

const cli = readJson("apps/cli/package.json");
const manifests = [
  cli,
  readJson("packages/core/package.json"),
  readJson("packages/generator/package.json"),
  readJson("packages/parser-bridge/package.json"),
];
// Third-party runtime dependencies stay external and are installed by npm.
const dependencies = Object.fromEntries(
  manifests
    .flatMap((manifest) => Object.entries(manifest.dependencies ?? {}))
    .filter(([name]) => !name.startsWith("@astronaut/"))
    .sort(([a], [b]) => a.localeCompare(b)),
);

rmSync(out, { recursive: true, force: true });
mkdirSync(out, { recursive: true });

await build({
  entryPoints: [join(root, "apps/cli/dist/bin.js")],
  outfile: join(out, "dist/bin.js"),
  bundle: true,
  platform: "node",
  format: "esm",
  target: "node20",
  external: Object.keys(dependencies),
});
chmodSync(join(out, "dist/bin.js"), 0o755);

// Framework-dependent and without a native app host: the same files run on
// every OS through `dotnet exec`.
execFileSync(
  "dotnet",
  [
    "publish",
    join(root, "analyzers/dotnet/src/AsTronaut.Analyzer/AsTronaut.Analyzer.csproj"),
    "-c",
    "Release",
    "-o",
    join(out, "analyzer"),
    "-p:UseAppHost=false",
    "-p:DebugType=none",
    "-p:SatelliteResourceLanguages=en",
  ],
  { stdio: "inherit" },
);

copyFileSync(join(root, "README.md"), join(out, "README.md"));
copyFileSync(join(root, "LICENSE"), join(out, "LICENSE"));
copyFileSync(join(root, "scripts/THIRD-PARTY-NOTICES.txt"), join(out, "THIRD-PARTY-NOTICES.txt"));

const manifest = {
  name: "astronaut-openapi",
  version: cli.version,
  description: "Generate OpenAPI 3.1 from ASP.NET Core source code with static analysis",
  license: "MIT",
  type: "module",
  bin: { astronaut: "dist/bin.js" },
  files: ["dist", "analyzer", "THIRD-PARTY-NOTICES.txt"],
  engines: readJson("package.json").engines,
  repository: { type: "git", url: "git+https://github.com/bqrayvzdgn/ASTronaut.git" },
  homepage: "https://github.com/bqrayvzdgn/ASTronaut#readme",
  bugs: "https://github.com/bqrayvzdgn/ASTronaut/issues",
  keywords: ["openapi", "swagger", "aspnet", "dotnet", "roslyn", "cli"],
  dependencies,
};
writeFileSync(join(out, "package.json"), `${JSON.stringify(manifest, null, 2)}\n`);

execSync("npm pack", { cwd: out, stdio: "inherit" });
