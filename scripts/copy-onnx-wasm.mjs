// Copies the ONNX Runtime Web files that Transformers.js loads at runtime into wwwroot/wasm,
// so speech transcription never fetches them from a CDN. app.js points ONNX Runtime here.
import { copyFile, mkdir, readFile, rm } from "node:fs/promises";
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";

const sourceDirectory = resolve("node_modules/onnxruntime-web/dist");
const outputDirectory = resolve("wwwroot/wasm");

// Transformers.js uses the asyncify build, or the plain build on Safari below 26 without WebGPU.
export const onnxRuntimeFiles = [
  "ort-wasm-simd-threaded.asyncify.mjs",
  "ort-wasm-simd-threaded.asyncify.wasm",
  "ort-wasm-simd-threaded.mjs",
  "ort-wasm-simd-threaded.wasm"
];

export async function onnxRuntimeVersion() {
  const manifest = JSON.parse(await readFile(resolve("node_modules/onnxruntime-web/package.json"), "utf8"));
  return manifest.version;
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  await rm(outputDirectory, { recursive: true, force: true });
  await mkdir(outputDirectory, { recursive: true });
  for (const file of onnxRuntimeFiles) {
    try {
      await copyFile(resolve(sourceDirectory, file), resolve(outputDirectory, file));
    } catch (error) {
      throw new Error(`Could not copy ONNX Runtime file ${file}. Run npm ci first.`, { cause: error });
    }
  }
  console.log(`Copied ONNX Runtime Web ${await onnxRuntimeVersion()} files to wwwroot/wasm.`);
}
