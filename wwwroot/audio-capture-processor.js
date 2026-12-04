class VoiceCaptureProcessor extends AudioWorkletProcessor {
  constructor() {
    super();
    this.chunkSize = 4096;
    this.samples = new Float32Array(this.chunkSize);
    this.offset = 0;
    this.port.onmessage = (event) => {
      if (event.data === "flush") {
        this.sendChunk(this.offset);
        this.port.postMessage({ type: "flushed" });
      }
    };
  }

  process(inputs) {
    const input = inputs[0]?.[0];
    if (!input) return true;

    let inputOffset = 0;
    while (inputOffset < input.length) {
      const count = Math.min(input.length - inputOffset, this.chunkSize - this.offset);
      this.samples.set(input.subarray(inputOffset, inputOffset + count), this.offset);
      this.offset += count;
      inputOffset += count;

      if (this.offset === this.chunkSize) this.sendChunk(this.chunkSize);
    }

    return true;
  }

  sendChunk(length) {
    if (length === 0) return;
    const samples = this.samples.slice(0, length);
    this.port.postMessage({ type: "audio", samples }, [samples.buffer]);
    this.samples = new Float32Array(this.chunkSize);
    this.offset = 0;
  }
}

registerProcessor("voice-capture-processor", VoiceCaptureProcessor);
