// Regenerates sbom.cdx.json (CycloneDX 1.6) from package-lock.json, the bundled Whisper files and
// the bundled ONNX Runtime Web files. Run after download-model.mjs and copy-onnx-wasm.mjs.
// The output has no timestamp or random serial number, so it only changes when an input changes.
import { createHash } from "node:crypto";
import { createReadStream } from "node:fs";
import { readFile, stat, writeFile } from "node:fs/promises";
import { relative, resolve } from "node:path";
import { onnxRuntimeFiles, onnxRuntimeVersion } from "./copy-onnx-wasm.mjs";
import { files as whisperFiles, modelDirectory, modelId, revision } from "./download-model.mjs";

const projectRoot = resolve(".");
const lock = JSON.parse(await readFile("package-lock.json", "utf8"));
const rootPackage = lock.packages[""];
const appRef = "chatbot";

const images = [
  { ref: "node-builder-image", name: "node", version: "22-bookworm-slim", description: "Build-stage image used to bundle the browser application." },
  { ref: "dotnet-sdk-image", name: "mcr.microsoft.com/dotnet/sdk", version: "11.0", description: "Build-stage image declared in Dockerfile." },
  { ref: "aspnet-runtime-image", name: "mcr.microsoft.com/dotnet/aspnet", version: "11.0", description: "Runtime image declared in Dockerfile.", dependsOn: ["aspnetcore-framework"] },
  { ref: "ollama-container", name: "ollama/ollama", version: "latest", description: "Ollama image declared in Dockerfile.ollama. The floating latest tag is not pinned to an image digest.", dependsOn: ["qwen-model"] }
];

// --- npm packages -----------------------------------------------------------------------------

const packageEntries = Object.entries(lock.packages).filter(([location]) => location.startsWith("node_modules/"));
const refByLocation = new Map(packageEntries.map(([location, metadata]) => [location, `${packageName(location, metadata)}@${metadata.version}`]));

const npmComponents = new Map();
const npmDependencies = new Map();
for (const [location, metadata] of packageEntries) {
  const ref = refByLocation.get(location);
  const name = packageName(location, metadata);
  npmComponents.set(ref, {
    "bom-ref": ref,
    type: "library",
    name,
    version: metadata.version,
    scope: metadata.dev || metadata.optional ? "optional" : "required",
    purl: `pkg:npm/${name.replace(/^@/, "%40")}@${metadata.version}`,
    properties: metadata.dev ? [{ name: "cdx:npm:package:development", value: "true" }] : [],
    externalReferences: metadata.resolved ? [{ type: "distribution", url: metadata.resolved }] : [],
    hashes: integrityHashes(metadata.integrity),
    licenses: metadata.license ? [licenseChoice(metadata.license)] : []
  });

  const dependsOn = new Set(npmDependencies.get(ref) ?? []);
  for (const dependency of Object.keys({ ...metadata.dependencies, ...metadata.optionalDependencies, ...metadata.peerDependencies })) {
    const target = resolvePackage(location, dependency);
    if (target) dependsOn.add(target);
  }
  npmDependencies.set(ref, [...dependsOn].sort());
}

const directNpmRefs = Object.keys({ ...rootPackage.dependencies, ...rootPackage.devDependencies })
  .map((name) => resolvePackage("", name))
  .filter(Boolean)
  .sort();

// --- Bundled files ----------------------------------------------------------------------------

const whisperComponents = [];
for (const file of whisperFiles) {
  const path = resolve(modelDirectory, file.path);
  whisperComponents.push(await fileComponent(`whisper-file-${slug(file.path)}`, path, revision));
}

const ortVersion = await onnxRuntimeVersion();
const ortComponents = [];
for (const file of onnxRuntimeFiles) {
  ortComponents.push(await fileComponent(`onnxruntime-web-file-${slug(file)}`, resolve("wwwroot/wasm", file), ortVersion));
}

const whisperBytes = whisperComponents.reduce((total, component) => total + sizeOf(component), 0);
const ortRef = npmRefNamed("onnxruntime-web");

// --- Assemble ---------------------------------------------------------------------------------

const components = [
  ...images.map(({ ref, name, version, description }) => ({ type: "container", "bom-ref": ref, name, version, description })),
  {
    type: "framework",
    "bom-ref": "aspnetcore-framework",
    name: "Microsoft.AspNetCore.App",
    version: "11.0.0",
    description: "Shared framework used by the net11.0 web application; no NuGet package references are declared."
  },
  {
    type: "machine-learning-model",
    "bom-ref": "qwen-model",
    name: "qwen2.5",
    version: "3b",
    description: "Model tag qwen2.5:3b, downloaded by the Ollama container on startup when absent.",
    externalReferences: [{ type: "website", url: "https://ollama.com/library/qwen2.5" }]
  },
  {
    type: "machine-learning-model",
    "bom-ref": "whisper-model",
    name: modelId,
    version: revision,
    description: "English Whisper tiny ONNX model, Q4 quantized and bundled for optional offline browser transcription; disabled by default.",
    properties: [
      { name: "feature.configKey", value: "Chatbot:SpeechRecognitionEnabled" },
      { name: "feature.defaultEnabled", value: "false" },
      { name: "model.runtime", value: `Transformers.js ${npmVersion("@huggingface/transformers")} with ONNX Runtime Web ${ortVersion}` },
      { name: "model.runtimeNetworkPolicy", value: "Remote model loading disabled; ONNX Runtime files served from /wasm/" },
      { name: "model.assetCount", value: String(whisperComponents.length) },
      { name: "model.assetTotalBytes", value: String(whisperBytes) }
    ],
    externalReferences: [{ type: "website", url: `https://huggingface.co/${modelId}/tree/${revision}` }]
  },
  ...whisperComponents,
  ...ortComponents,
  ...[...npmComponents.values()].sort((a, b) => a["bom-ref"].localeCompare(b["bom-ref"]))
];

const dependencies = [
  {
    ref: appRef,
    dependsOn: [...images.map((image) => image.ref), "aspnetcore-framework", "whisper-model", ...directNpmRefs]
  },
  ...images.map(({ ref, dependsOn }) => (dependsOn ? { ref, dependsOn } : { ref })),
  { ref: "aspnetcore-framework" },
  { ref: "qwen-model" },
  { ref: "whisper-model", dependsOn: whisperComponents.map((component) => component["bom-ref"]) },
  ...whisperComponents.map((component) => ({ ref: component["bom-ref"] })),
  ...ortComponents.map((component) => ({ ref: component["bom-ref"] })),
  ...[...npmDependencies.entries()]
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([ref, dependsOn]) => ({
      ref,
      dependsOn: ref === ortRef ? [...dependsOn, ...ortComponents.map((component) => component["bom-ref"])] : dependsOn
    }))
];

const bom = {
  bomFormat: "CycloneDX",
  specVersion: "1.6",
  version: 1,
  metadata: {
    tools: { components: [{ type: "application", name: "scripts/generate-sbom.mjs" }] },
    component: {
      type: "application",
      "bom-ref": appRef,
      name: "Project One Chatbot",
      version: rootPackage.version,
      description: "ASP.NET Core chatbot with streamed Ollama replies, sanitized Markdown formatting, and optional offline browser Whisper transcription."
    }
  },
  components,
  dependencies
};

await writeFile("sbom.cdx.json", `${JSON.stringify(bom, null, 2)}\n`);
console.log(`Wrote sbom.cdx.json with ${components.length} components.`);

// --- Helpers ----------------------------------------------------------------------------------

function packageName(location, metadata) {
  return metadata.name ?? location.slice(location.lastIndexOf("node_modules/") + "node_modules/".length);
}

// Node module resolution over package-lock locations: nearest node_modules first, then each ancestor.
function resolvePackage(fromLocation, name) {
  let directory = fromLocation;
  while (true) {
    const candidate = directory ? `${directory}/node_modules/${name}` : `node_modules/${name}`;
    if (refByLocation.has(candidate)) return refByLocation.get(candidate);
    if (!directory) return undefined;
    const parent = directory.lastIndexOf("/node_modules/");
    directory = parent >= 0 ? directory.slice(0, parent) : "";
  }
}

function npmRefNamed(name) {
  return refByLocation.get(`node_modules/${name}`);
}

function npmVersion(name) {
  return lock.packages[`node_modules/${name}`]?.version ?? "unknown";
}

function integrityHashes(integrity) {
  const algorithms = { sha1: "SHA-1", sha256: "SHA-256", sha384: "SHA-384", sha512: "SHA-512" };
  return (integrity ?? "").split(/\s+/).filter(Boolean).flatMap((entry) => {
    const separator = entry.indexOf("-");
    const alg = algorithms[entry.slice(0, separator)];
    return alg ? [{ alg, content: Buffer.from(entry.slice(separator + 1), "base64").toString("hex") }] : [];
  });
}

function licenseChoice(license) {
  return /^[A-Za-z0-9.+-]+$/.test(license) ? { license: { id: license } } : { expression: license };
}

async function fileComponent(ref, path, version) {
  let size;
  try {
    size = (await stat(path)).size;
  } catch (error) {
    throw new Error(`${relative(projectRoot, path)} is missing. Run npm run build first.`, { cause: error });
  }

  const hash = createHash("sha256");
  for await (const chunk of createReadStream(path)) hash.update(chunk);
  const relativePath = relative(projectRoot, path);
  return {
    type: "file",
    "bom-ref": ref,
    name: relativePath.split("/").pop(),
    version,
    scope: "required",
    hashes: [{ alg: "SHA-256", content: hash.digest("hex") }],
    properties: [
      { name: "file.path", value: relativePath },
      { name: "file.sizeBytes", value: String(size) }
    ]
  };
}

function sizeOf(component) {
  return Number(component.properties.find((property) => property.name === "file.sizeBytes").value);
}

function slug(path) {
  return path.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "");
}
