import { createHash } from "node:crypto";
import { createReadStream, createWriteStream } from "node:fs";
import { mkdir, rename, stat, unlink } from "node:fs/promises";
import { dirname, resolve } from "node:path";
import { Readable } from "node:stream";
import { pipeline } from "node:stream/promises";
import { pathToFileURL } from "node:url";

export const modelId = "onnx-community/whisper-tiny.en";
export const revision = "3a6d57ee9c665610614068e8592d8baee0188181";
export const modelDirectory = resolve("wwwroot/models", modelId);
export const files = [
  { path: "config.json", size: 2197, algorithm: "git-sha1", digest: "909d31b7c4123f177a3cb4c536a115d8ed758d4e" },
  { path: "generation_config.json", size: 1646, algorithm: "git-sha1", digest: "c4a4cdec79d2ecbce5b0c7d0cdefd8fec293da1f" },
  { path: "preprocessor_config.json", size: 339, algorithm: "git-sha1", digest: "91876762a536a746d268353c5cba57286e76b058" },
  { path: "tokenizer.json", size: 2405679, algorithm: "git-sha1", digest: "b5bd266de2f9b9a68efe13fb48ac6830ca71c0bb" },
  { path: "tokenizer_config.json", size: 282662, algorithm: "git-sha1", digest: "220314442bbc85c24bb2ee0b4b8d682615dd79e7" },
  { path: "onnx/decoder_model_merged_q4.onnx", size: 86712166, algorithm: "sha256", digest: "57d4303f3bbc8bb4016273b172285236f5719c75e8a7d23b7265cfa1d71494a4" },
  { path: "onnx/encoder_model_q4.onnx", size: 9020667, algorithm: "sha256", digest: "bb73f790e63906c9e9d02c4e3abf55817dd16fd7ef7c7f4754c1395202191b29" }
];

async function digestFile(filePath, algorithm, size) {
  const hash = createHash(algorithm === "git-sha1" ? "sha1" : "sha256");
  if (algorithm === "git-sha1") hash.update(`blob ${size}\0`);
  for await (const chunk of createReadStream(filePath)) hash.update(chunk);
  return hash.digest("hex");
}

async function isValidLocalFile(file) {
  const destination = resolve(modelDirectory, file.path);
  let localStat;
  try {
    localStat = await stat(destination);
  } catch (error) {
    if (error.code === "ENOENT") return false;
    throw error;
  }
  if (localStat.size !== file.size) return false;
  return (await digestFile(destination, file.algorithm, file.size)) === file.digest;
}

async function downloadFile(file) {
  if (await isValidLocalFile(file)) {
    console.log(`Using cached model file ${file.path}`);
    return;
  }

  const destination = resolve(modelDirectory, file.path);
  const temporaryPath = `${destination}.download`;
  const url = `https://huggingface.co/${modelId}/resolve/${revision}/${file.path}`;
  await mkdir(dirname(destination), { recursive: true });

  try {
    const response = await fetch(url);
    if (!response.ok || !response.body) {
      throw new Error(`Download returned HTTP ${response.status}`);
    }

    await pipeline(Readable.fromWeb(response.body), createWriteStream(temporaryPath));
    const localStat = await stat(temporaryPath);
    const digest = await digestFile(temporaryPath, file.algorithm, localStat.size);
    if (localStat.size !== file.size || digest !== file.digest) {
      throw new Error(`Integrity check failed for ${file.path}`);
    }

    await rename(temporaryPath, destination);
    console.log(`Downloaded model file ${file.path}`);
  } catch (error) {
    await unlink(temporaryPath).catch((cleanupError) => {
      if (cleanupError.code !== "ENOENT") throw cleanupError;
    });
    throw new Error(`Could not prepare local Whisper model file ${file.path}: ${error.message}`, { cause: error });
  }
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  await Promise.all(files.map(downloadFile));
  console.log(`Whisper model ${modelId} is ready for offline use.`);
}
