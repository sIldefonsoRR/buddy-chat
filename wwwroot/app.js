import DOMPurify from "dompurify";
import { marked } from "marked";

const transcriptionModel = "onnx-community/whisper-tiny.en";
const form = document.querySelector("#chat-form");
const input = document.querySelector("#message-input");
const messages = document.querySelector("#messages");
const sendButton = document.querySelector("#send-button");
const voiceButton = document.querySelector("#voice-button");
const status = document.querySelector("#status");
const loginForm = document.querySelector("#login-form");
const loginPanel = document.querySelector("#login-panel");
const loginStatus = document.querySelector("#login-status");
const loginButton = document.querySelector("#login-button");
const chatPanel = document.querySelector("#chat-panel");
const logoutButton = document.querySelector("#logout-button");
const chatbotName = document.querySelector(".chat-header h1");
const avatar = document.querySelector(".avatar");
const greeting = document.querySelector(".bot-message p");
const voiceInputSupported = Boolean(navigator.mediaDevices?.getUserMedia && window.AudioContext && window.AudioWorkletNode);
let maxMessageLength = null;
let responseMode = "stream";
let transcriberPromise = null;
let audioCapture = null;
let microphoneStream = null;
let audioChunks = [];
let isRecording = false;
let recordingTimeout = null;
let voiceInputBeforeRecording = "";

function renderMarkdown(container, markdown) {
  const html = marked.parse(markdown, { gfm: true, breaks: true });
  container.innerHTML = DOMPurify.sanitize(html, {
    FORBID_TAGS: ["img", "iframe", "audio", "video"]
  });
}

function addMessage(text, className) {
  const article = document.createElement("article");
  article.className = `message ${className}`;
  const content = document.createElement("div");
  content.className = "message-content";
  if (className === "bot-message") {
    renderMarkdown(content, text);
  } else {
    content.textContent = text;
  }
  article.append(content);
  messages.append(article);
  messages.scrollTop = messages.scrollHeight;
  return content;
}

async function loadChatbotInfo() {
  try {
    const response = await fetch("/chatbot-info");
    if (!response.ok) throw new Error("Chatbot settings could not be loaded.");
    const info = await response.json();
    const name = typeof info.name === "string" && info.name.trim() ? info.name.trim() : "Chatbot";
    if (!Number.isSafeInteger(info.maxMessageLength) || info.maxMessageLength < 1) {
      throw new Error("Chatbot message limit could not be loaded.");
    }
    if (typeof info.speechRecognitionEnabled !== "boolean") {
      throw new Error("Speech recognition settings could not be loaded.");
    }
    maxMessageLength = info.maxMessageLength;
    input.maxLength = maxMessageLength;
    input.value = input.value.slice(0, maxMessageLength);
    voiceButton.hidden = !info.speechRecognitionEnabled;
    responseMode = info.responseMode === "once" ? "once" : "stream";
    chatbotName.textContent = name;
    avatar.textContent = [...name][0].toUpperCase();
    greeting.textContent = `Hi! I'm ${name}. How can I help?`;
    document.title = name;
    if (info.speechRecognitionEnabled) setupVoiceInput();
  } catch (error) {
    status.textContent = error.message || "Chatbot settings could not be loaded.";
  }
}

function showLogin(message = "") {
  chatPanel.hidden = true;
  loginPanel.hidden = false;
  loginStatus.textContent = message;
  document.querySelector("#username-input").focus();
}

async function showChat() {
  loginPanel.hidden = true;
  chatPanel.hidden = false;
  await loadChatbotInfo();
}

async function initializeAuthentication() {
  try {
    const response = await fetch("/auth/session");
    if (response.status === 401) {
      showLogin();
      return;
    }
    if (!response.ok) throw new Error("Your session could not be checked.");
    await showChat();
  } catch (error) {
    showLogin(error.message || "Your session could not be checked.");
  }
}

async function readStream(response, content) {
  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  let markdown = "";
  let completed = false;

  async function processFrame(frame) {
    let eventName = "message";
    const data = [];
    for (const line of frame.split("\n")) {
      if (line.startsWith("event:")) eventName = line.slice(6).trim();
      if (line.startsWith("data:")) data.push(line.slice(5).trim());
    }
    if (!data.length) return;

    const payload = JSON.parse(data.join("\n"));
    if (eventName === "error") throw new Error(payload.error || "The reply stream failed.");
    if (eventName === "done") {
      completed = true;
      return;
    }
    markdown += payload.token || "";
    content.textContent = markdown;
    messages.scrollTop = messages.scrollHeight;
    await new Promise((resolve) => requestAnimationFrame(resolve));
  }

  while (true) {
    const { value, done } = await reader.read();
    buffer += decoder.decode(value, { stream: !done }).replace(/\r\n/g, "\n");
    let separator;
    while ((separator = buffer.indexOf("\n\n")) !== -1) {
      await processFrame(buffer.slice(0, separator));
      buffer = buffer.slice(separator + 2);
    }
    if (done) break;
  }

  if (buffer.trim()) await processFrame(buffer);
  renderMarkdown(content, markdown);
  if (!completed) throw new Error("The reply was cut off before it finished. Please try again.");
}

// Transformers.js points ONNX Runtime at a CDN by default. Keep the file variant it picked
// (asyncify, or plain on older Safari) but load it from the copy that the build places in /wasm/.
function useBundledOnnxRuntime(env) {
  const wasm = env.backends.onnx.wasm;
  const paths = wasm.wasmPaths;
  const local = (url) => `/wasm/${String(url).split("/").pop()}`;
  wasm.wasmPaths = paths && typeof paths === "object"
    ? { mjs: local(paths.mjs), wasm: local(paths.wasm) }
    : "/wasm/";
}

function getTranscriber() {
  if (!transcriberPromise) {
    transcriberPromise = import("@huggingface/transformers").then(({ env, pipeline }) => {
      env.useBrowserCache = true;
      env.useWasmCache = true;
      env.allowLocalModels = true;
      env.allowRemoteModels = false;
      env.localModelPath = "/models/";
      useBundledOnnxRuntime(env);
      return pipeline("automatic-speech-recognition", transcriptionModel, {
        dtype: "q4",
        revision: "3a6d57ee9c665610614068e8592d8baee0188181",
      });
    }).catch((error) => {
      transcriberPromise = null;
      throw error;
    });
  }

  return transcriberPromise;
}

async function resampleAudioForTranscription(audioBuffer) {
  const OfflineAudioContext = window.OfflineAudioContext || window.webkitOfflineAudioContext;
  if (!OfflineAudioContext) {
    throw new Error("This browser does not support local audio processing.");
  }

  const sampleRate = 16000;
  const frameCount = Math.ceil(audioBuffer.duration * sampleRate);
  const offlineContext = new OfflineAudioContext(1, frameCount, sampleRate);
  const source = offlineContext.createBufferSource();
  source.buffer = audioBuffer;
  source.connect(offlineContext.destination);
  source.start();
  const resampledAudio = await offlineContext.startRendering();
  return resampledAudio.getChannelData(0);
}

function setRecordingState(recording) {
  isRecording = recording;
  voiceButton.setAttribute("aria-pressed", String(recording));
  voiceButton.setAttribute("aria-label", recording ? "Stop recording" : "Start voice input");
  voiceButton.title = recording ? "Stop recording" : "Start voice input";
}

async function releaseAudioCapture(capture) {
  capture.source.disconnect();
  capture.processor.disconnect();
  capture.mute.disconnect();
  microphoneStream?.getTracks().forEach((track) => track.stop());
  microphoneStream = null;
  if (capture.context.state !== "closed") await capture.context.close();
  if (audioCapture === capture) audioCapture = null;
}

async function transcribeRecording(audioBuffer) {
  try {
    status.textContent = "Loading the bundled speech model...";
    let transcriber;
    try {
      transcriber = await getTranscriber();
    } catch (error) {
      throw new Error(`Could not load the bundled speech model. Rebuild the app with internet access so the model files are included. ${error.message || ""}`);
    }

    status.textContent = "Transcribing audio on this device...";
    const audio = await resampleAudioForTranscription(audioBuffer);
    const result = await transcriber(audio, { chunk_length_s: 30, stride_length_s: 5 });
    const transcript = result.text?.trim();

    if (!transcript) {
      status.textContent = "No speech was detected. Try recording again.";
      return;
    }

    input.value = [voiceInputBeforeRecording, transcript].filter(Boolean).join(" ").slice(0, maxMessageLength ?? Number.MAX_SAFE_INTEGER);
    status.textContent = "Transcription ready. Review it before sending.";
    input.focus();
  } catch (error) {
    status.textContent = `Local transcription failed. ${error.message || ""}`;
  } finally {
    voiceButton.disabled = false;
    audioChunks = [];
  }
}

function setupVoiceInput() {
  if (!voiceInputSupported) {
    voiceButton.disabled = true;
    voiceButton.title = "Local audio recording is not supported in this browser.";
    status.textContent = "Local audio recording is not supported in this browser.";
    return;
  }

  voiceButton.addEventListener("click", async () => {
    status.textContent = "";

    if (isRecording) {
      await stopRecording();
      return;
    }

    voiceButton.disabled = true;
    voiceInputBeforeRecording = input.value.trim();

    let context;
    try {
      microphoneStream = await navigator.mediaDevices.getUserMedia({ audio: true });
      audioChunks = [];

      context = new AudioContext();
      await context.audioWorklet.addModule("/audio-capture-processor.js");
      const source = context.createMediaStreamSource(microphoneStream);
      const processor = new AudioWorkletNode(context, "voice-capture-processor");
      const mute = context.createGain();
      mute.gain.value = 0;
      audioCapture = { context, source, processor, mute, flush: null };
      processor.port.onmessage = (event) => {
        if (event.data.type === "audio") {
          audioChunks.push(event.data.samples);
        } else if (event.data.type === "flushed") {
          audioCapture?.flush?.();
        }
      };
      source.connect(processor);
      processor.connect(mute);
      mute.connect(context.destination);
      await context.resume();

      setRecordingState(true);
      voiceButton.disabled = false;
      status.textContent = "Recording. Press the microphone button again when finished.";
      recordingTimeout = window.setTimeout(() => {
        if (isRecording) {
          status.textContent = "Recording limit reached. Transcribing...";
          void stopRecording();
        }
      }, 30000);
    } catch (error) {
      if (audioCapture) await releaseAudioCapture(audioCapture);
      else {
        microphoneStream?.getTracks().forEach((track) => track.stop());
        if (context && context.state !== "closed") await context.close();
      }
      microphoneStream = null;
      setRecordingState(false);
      voiceButton.disabled = false;
      status.textContent = `Could not start recording. Check microphone permission and try again. ${error.message || ""}`;
    }
  });
}

async function stopRecording() {
  const capture = audioCapture;
  if (!capture) return;

  window.clearTimeout(recordingTimeout);
  setRecordingState(false);
  voiceButton.disabled = true;
  status.textContent = "Preparing your recording...";

  try {
    await new Promise((resolve) => {
      capture.flush = resolve;
      capture.processor.port.postMessage("flush");
    });

    const sampleCount = audioChunks.reduce((total, chunk) => total + chunk.length, 0);
    if (sampleCount === 0) throw new Error("No audio was captured. Try recording again.");

    const audioBuffer = capture.context.createBuffer(1, sampleCount, capture.context.sampleRate);
    const channel = audioBuffer.getChannelData(0);
    let offset = 0;
    for (const chunk of audioChunks) {
      channel.set(chunk, offset);
      offset += chunk.length;
    }

    await releaseAudioCapture(capture);
    await transcribeRecording(audioBuffer);
  } catch (error) {
    await releaseAudioCapture(capture);
    voiceButton.disabled = false;
    status.textContent = error.message || "Could not transcribe the recording locally.";
  }
}

initializeAuthentication();

loginForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  loginStatus.textContent = "";
  loginButton.disabled = true;

  const formData = new FormData(loginForm);
  try {
    const response = await fetch("/auth/login", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        username: formData.get("username"),
        password: formData.get("password")
      })
    });

    if (response.status === 401) throw new Error("Invalid username or password.");
    if (!response.ok) {
      const result = await response.json();
      throw new Error(result.error || "Sign-in failed.");
    }

    loginForm.reset();
    await showChat();
  } catch (error) {
    loginStatus.textContent = error.message || "Sign-in failed. Please try again.";
  } finally {
    loginButton.disabled = false;
  }
});

logoutButton.addEventListener("click", async () => {
  try {
    const response = await fetch("/auth/logout", { method: "POST" });
    if (!response.ok) throw new Error("Sign-out failed. Please try again.");
    showLogin();
  } catch (error) {
    status.textContent = error.message || "Sign-out failed. Please try again.";
  }
});

form.addEventListener("submit", async (event) => {
  event.preventDefault();
  const message = input.value.trim();
  if (!message) return;
  if (maxMessageLength !== null && message.length > maxMessageLength) {
    status.textContent = `Messages must be ${maxMessageLength} characters or fewer.`;
    return;
  }

  addMessage(message, "user-message");
  input.value = "";
  status.textContent = "";
  if (isRecording) void stopRecording();
  sendButton.disabled = true;
  voiceButton.disabled = true;

  try {
    const response = await fetch(responseMode === "stream" ? "/chat/stream" : "/chat", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ message })
    });

    if (response.status === 401) {
      showLogin("Your session has expired. Please sign in again.");
      return;
    }
    if (!response.ok) {
      const result = await response.json();
      throw new Error(result.error || result.detail || "The message could not be sent.");
    }

    if (responseMode === "once") {
      const result = await response.json();
      addMessage(result.reply, "bot-message");
      return;
    }

    const content = addMessage("", "bot-message");
    await readStream(response, content);
  } catch (error) {
    status.textContent = error.message || "Could not reach the chatbot. Please try again.";
  } finally {
    sendButton.disabled = false;
    voiceButton.disabled = !voiceInputSupported;
    input.focus();
  }
});
