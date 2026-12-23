// Draws triangles and lines on a canvas with WebGL. Shape only: one color, lit from the eye, with its edges.

const VERTEX = `#version 300 es
uniform mat4 view;
uniform vec2 aside;
in vec3 point;
in vec3 normal;
out vec3 side;
void main() {
  side = normal;
  gl_Position = view * vec4(point, 1.0);
  gl_Position.xy += aside * gl_Position.w;
}`;

// Both sides of a face are lit, as an open shell can be seen from inside.
const FACE = `#version 300 es
precision highp float;
uniform vec3 color, toEye, toLight;
uniform float cover;
in vec3 side;
out vec4 shade;
void main() {
  float size = length(side);
  vec3 n = size > 0.0 ? side / size : toEye;
  if (dot(n, toEye) < 0.0) n = -n;
  shade = vec4(color * (0.42 + 0.33 * max(dot(n, toEye), 0.0) + 0.25 * max(dot(n, toLight), 0.0)), cover);
}`;

const LINE = `#version 300 es
precision highp float;
uniform vec3 color;
uniform float cover;
in vec3 side;
out vec4 shade;
void main() { shade = vec4(color, cover); }`;

export class Scene {
  /** Throws when the browser cannot draw in 3D. */
  constructor(canvas) {
    this.canvas = canvas;
    this.shape = null;
    this.gl = canvas.getContext('webgl2', { antialias: true, alpha: true });
    if (!this.gl) throw new Error('This window cannot draw in 3D: WebGL 2 is not available.');
    this.#prepare();
    canvas.addEventListener('webglcontextlost', event => event.preventDefault());
    canvas.addEventListener('webglcontextrestored', () => { this.#prepare(); this.show(this.shape); this.onRestored?.(); });
  }

  #prepare() {
    this.programs = { face: this.#program(FACE), line: this.#program(LINE) };
    this.parts = [];
  }

  #program(fragment) {
    const { gl } = this;
    const program = gl.createProgram();
    for (const [type, source] of [[gl.VERTEX_SHADER, VERTEX], [gl.FRAGMENT_SHADER, fragment]]) {
      const shader = gl.createShader(type);
      gl.shaderSource(shader, source);
      gl.compileShader(shader);
      gl.attachShader(program, shader);
    }
    // The same places in both programs, so that either can draw any part.
    gl.bindAttribLocation(program, 0, 'point');
    gl.bindAttribLocation(program, 1, 'normal');
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS) && !gl.isContextLost()) throw new Error(`The 3D view could not start: ${gl.getProgramInfoLog(program)}`);
    return program;
  }

  /** Take what /api/preview gives, or null for nothing. */
  show(shape) {
    const { gl } = this;
    for (const part of this.parts) {
      gl.deleteVertexArray(part.array);
      part.buffers.forEach(buffer => gl.deleteBuffer(buffer));
    }
    this.shape = shape;
    this.parts = shape ? [
      this.#part('face', gl.TRIANGLES, shape.points, shape.normals, shape.triangles),
      this.#part('line', gl.LINES, shape.lines)
    ].filter(part => part.count) : [];
  }

  #part(kind, mode, points, normals, indices) {
    const { gl } = this;
    const array = gl.createVertexArray();
    const buffers = [];
    const fill = (target, data) => {
      const buffer = gl.createBuffer();
      buffers.push(buffer);
      gl.bindBuffer(target, buffer);
      gl.bufferData(target, data, gl.STATIC_DRAW);
    };
    gl.bindVertexArray(array);
    [points, normals].forEach((numbers, i) => {
      if (!numbers) return;
      fill(gl.ARRAY_BUFFER, new Float32Array(numbers));
      gl.enableVertexAttribArray(i);
      gl.vertexAttribPointer(i, 3, gl.FLOAT, false, 0, 0);
    });
    if (indices) fill(gl.ELEMENT_ARRAY_BUFFER, new Uint32Array(indices));
    gl.bindVertexArray(null);
    return { kind, mode, array, buffers, indexed: !!indices, count: indices ? indices.length : points.length / 3 };
  }

  /**
   * colors: { face, line, chosen }, each three numbers from 0 to 1. The ground is that of the canvas.
   * chosen: a part of the shape that stands out, as /api/preview gives it, or null.
   */
  draw(camera, colors, chosen = null) {
    const { gl, canvas } = this;
    const [width, height] = [canvas.clientWidth, canvas.clientHeight].map(n => Math.max(1, Math.round(n * devicePixelRatio)));
    if (canvas.width !== width || canvas.height !== height) Object.assign(canvas, { width, height });
    gl.viewport(0, 0, width, height);
    gl.clearColor(0, 0, 0, 0);
    gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
    gl.enable(gl.DEPTH_TEST);
    gl.depthFunc(gl.LEQUAL);
    // Faces go back a little, so that their edges are not half hidden in them.
    gl.enable(gl.POLYGON_OFFSET_FILL);
    gl.polygonOffset(1, 1);
    const { right, up, back } = camera.axes;
    const light = back.map((b, i) => 0.6 * b + 0.7 * up[i] - 0.4 * right[i]);
    const matrix = camera.matrix(width / height);
    const paint = (part, color, { first = 0, count = part.count, cover = 1, aside = [0, 0] } = {}) => {
      const program = this.programs[part.kind];
      const at = name => gl.getUniformLocation(program, name);
      gl.useProgram(program);
      gl.uniformMatrix4fv(at('view'), false, matrix);
      gl.uniform2fv(at('aside'), aside);
      gl.uniform1f(at('cover'), cover);
      gl.uniform3fv(at('color'), color);
      gl.uniform3fv(at('toEye'), back);
      gl.uniform3fv(at('toLight'), light);
      gl.bindVertexArray(part.array);
      if (part.indexed) gl.drawElements(part.mode, count, gl.UNSIGNED_INT, first * 4);
      else gl.drawArrays(part.mode, first, count);
    };
    for (const part of this.parts) paint(part, colors[part.kind]);

    if (chosen) {
      const [face, line] = ['face', 'line'].map(kind => this.parts.find(part => part.kind === kind));
      if (chosen.triangles[1] && face) {
        const range = { first: chosen.triangles[0] * 3, count: chosen.triangles[1] * 3 };
        // Faintly through what is before it, and then in full where it can be seen.
        gl.enable(gl.BLEND);
        gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
        gl.disable(gl.DEPTH_TEST);
        paint(face, colors.chosen, { ...range, cover: 0.25 });
        gl.enable(gl.DEPTH_TEST);
        gl.disable(gl.BLEND);
        paint(face, colors.chosen, range);
      } else if (chosen.lines[1] && line) {
        // A graphics card draws lines one pixel wide, so a wide one is several beside each other.
        gl.disable(gl.DEPTH_TEST);
        const wide = Math.round(1.5 * devicePixelRatio);
        for (let x = -wide; x <= wide; x++)
          for (let y = -wide; y <= wide; y++)
            if (Math.hypot(x, y) <= wide + 0.3) paint(line, colors.chosen, { first: chosen.lines[0] * 2, count: chosen.lines[1] * 2, aside: [2 * x / width, 2 * y / height] });
      }
    }
    gl.bindVertexArray(null);
  }

  /** Give the graphics card its memory back. A page can have only some 16 of these. */
  dispose() { this.gl.getExtension('WEBGL_lose_context')?.loseContext(); }
}
