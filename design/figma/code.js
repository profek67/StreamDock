// Add the editable StreamDock frosted-glass design using the app's local wallpaper.
const palette = {
  Canvas: '#cfdaf7', Surface: '#f1f3fc', Rail: '#e8edfb', Ink: '#18243c', Muted: '#43536e',
  Border: '#a6b3d3', Control: '#b7c1dc', Rim: '#ffffff', Accent: '#5147b8', AccentTint: '#e4e1fb', AccentInk: '#ffffff',
  Activity: '#e6eeff', ActivityText: '#43536e', ActivityLine: '#4a4db4', ActivityGrid: '#a7b3d6',
  Success: '#236552', SuccessTint: '#d7f0e7', Warning: '#874a28', WarningTint: '#fae8d8',
  Error: '#9c304e', ErrorTint: '#fbe2eb', Field: '#f6f8ff', Brand: '#4e41c3', White: '#ffffff',
  Blue: '#355396', BlueTint: '#dae4fc', Violet: '#544294', VioletTint: '#dfdcfd',
};
const roles = {
  Canvas: 'Surface/Canvas', Surface: 'Surface/Glass', Rail: 'Surface/Navigation', Field: 'Surface/Input',
  Ink: 'Text/Primary', Muted: 'Text/Secondary', AccentInk: 'Text/On accent', ActivityText: 'Text/Telemetry',
  Rim: 'Border/Glass edge', Border: 'Border/Subtle', Control: 'Border/Control', ActivityGrid: 'Border/Chart grid',
  Accent: 'Action/Primary', AccentTint: 'Action/Selected', ActivityLine: 'Icon/Live chart', Brand: 'Icon/Brand',
  Activity: 'Surface/Telemetry', Success: 'Text/Success', SuccessTint: 'Surface/Success',
  Warning: 'Text/Warning', WarningTint: 'Surface/Warning', Error: 'Text/Error', ErrorTint: 'Surface/Error',
  White: 'Icon/On brand', Blue: 'Text/Scheduled', BlueTint: 'Surface/Scheduled',
  Violet: 'Icon/Archive', VioletTint: 'Surface/Archive',
};
const colors = new Map();
const radii = new Map();
const spacing = new Map();
const styles = new Map();
const styling = [];
const font = {};
let wallpaper;
const icons = {
  down: 'M12 3v13m-5-5 5 5 5-5', tray: 'M12 3v12m-5-5 5 5 5-5M4 16v5h16v-5',
  list: 'M4 6h16M4 12h16M4 18h16', clock: 'M12 7v5l3 2m6-2a9 9 0 1 1-18 0 9 9 0 0 1 18 0',
  pause: 'M9 4H6v16h3zM18 4h-3v16h3z', check: 'm5 12 4 4L19 6',
  alert: 'M12 7v6m0 4h.01m9-5a9 9 0 1 1-18 0 9 9 0 0 1 18 0', close: 'm6 6 12 12M18 6 6 18',
  search: 'm20 20-4-4m2-5a7 7 0 1 1-14 0 7 7 0 0 1 14 0',
  plus: 'M12 5v14M5 12h14', files: 'M8 6h8l4 4v10H8zM5 17H3V3h10v2',
  panel: 'M3 4h18v16H3zM15 4v16', activity: 'M3 12h4l3-7 4 14 3-7h4',
  filter: 'M4 7h16M7 12h10m-7 5h4', more: 'M5 12h.01M12 12h.01M19 12h.01',
  link: 'm10 13 4-4m-5 7-2 2a3 3 0 0 1-4-4l4-4a3 3 0 0 1 4 0m2-2 2-2a3 3 0 0 1 4 4l-4 4a3 3 0 0 1-4 0',
  folder: 'M3 6h7l2 3h9v11H3z', gear: 'M12 8a4 4 0 1 1 0 8 4 4 0 0 1 0-8m0-5v3m0 12v3M3 12h3m12 0h3m-15-6 2 2m8 8 2 2M6 18l2-2m8-8 2-2',
  dock: 'M12 6v7.4m-3.3-3.3 3.3 3.3 3.3-3.3M8.3 17.2h7.4',
  minimize: 'M5 12h14', maximize: 'M5 5h14v14H5z',
  archive: 'M4 4h16v4H4zm1 4h14v12H5zm5 4h4', shield: 'M12 21c5-2 8-5 8-10V5l-8-2-8 2v6c0 5 3 8 8 10zm-3-9 2 2 4-4',
};
const navigation = [['All downloads', 'list'], ['In progress', 'down'], ['Scheduled', 'clock'], ['Paused', 'pause'],
  ['Completed', 'check'], ['Failed', 'alert'], ['Canceled', 'close']];

function rgb(hex) {
  return { r: parseInt(hex.slice(1, 3), 16) / 255, g: parseInt(hex.slice(3, 5), 16) / 255, b: parseInt(hex.slice(5, 7), 16) / 255 };
}

function paint(value, opacity = 1) {
  const solid = { type: 'SOLID', color: rgb(palette[value] || value), opacity };
  return opacity === 1 && colors.has(value) ? figma.variables.setBoundVariableForPaint(solid, 'color', colors.get(value)) : solid;
}

function place(parent, node, name, x, y) {
  node.name = name;
  parent.appendChild(node);
  node.x = x;
  node.y = y;
  return node;
}

function box(parent, name, x, y, w, h, fill, radius = 0, border) {
  const frame = place(parent, figma.createFrame(), name, x, y);
  frame.resize(w, h);
  frame.clipsContent = false;
  frame.fills = fill ? [paint(fill)] : [];
  frame.cornerRadius = radius;
  if (radii.has(radius)) for (const corner of ['topLeftRadius', 'topRightRadius', 'bottomLeftRadius', 'bottomRightRadius']) {
    frame.setBoundVariable(corner, radii.get(radius));
  }
  if (border) frame.strokes = [paint(border)];
  return frame;
}

function label(parent, content, x, y, size = 13, color = 'Ink', weight = 'Regular') {
  const node = place(parent, figma.createText(), content, x, y);
  node.fontName = font[weight];
  const style = styles.get(size + '/' + weight);
  node.fontSize = size;
  node.characters = content;
  node.fills = [paint(color)];
  if (style) styling.push(node.setTextStyleIdAsync(style.id));
  return node;
}

function icon(parent, name, x, y, color = 'Muted', size = 18) {
  const path = icons[name] || icons.files;
  const node = place(parent, figma.createNodeFromSvg('<svg xmlns="http://www.w3.org/2000/svg" width="' + size + '" height="' + size +
    '" viewBox="0 0 24 24"><path d="' + path + '" fill="none" stroke="' + (palette[color] || color) +
    '" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>'), name + ' icon', x, y);
  for (const stroke of node.findAll(item => item.type === 'VECTOR')) stroke.strokes = [paint(color)];
  return node;
}

function button(parent, title, x, y, w, style = 'secondary', glyph = '') {
  const primary = style === 'primary';
  const node = box(parent, 'Button / ' + title, x, y, w, 38, primary ? 'Accent' : 'Surface', 11, 'Rim');
  if (primary) softenButton(node);
  else node.fills = [paint('White', .61)];
  const color = primary ? 'AccentInk' : 'Ink';
  node.layoutMode = 'HORIZONTAL';
  node.primaryAxisSizingMode = 'FIXED';
  node.counterAxisSizingMode = 'FIXED';
  node.counterAxisAlignItems = 'CENTER';
  node.primaryAxisAlignItems = 'CENTER';
  node.paddingLeft = node.paddingRight = 8;
  node.itemSpacing = 6;
  node.setBoundVariable('paddingLeft', spacing.get(8));
  node.setBoundVariable('paddingRight', spacing.get(8));
  node.setBoundVariable('itemSpacing', spacing.get(6));
  if (glyph) icon(node, glyph, 0, 0, color, 17);
  label(node, title, 0, 0, 13, color, 'Bold');
  return node;
}

function gradient(from, to, skew = 0, upperOpacity = 1, lowerOpacity = 1) {
  return { type: 'GRADIENT_LINEAR', gradientTransform: [[1, skew, 0], [0, 1, 0]],
    gradientStops: [
      { position: 0, color: { ...rgb(from), a: upperOpacity } },
      { position: 1, color: { ...rgb(to), a: lowerOpacity } },
    ] };
}

function softCorners(node, radius) {
  for (const corner of ['topLeftRadius', 'topRightRadius', 'bottomLeftRadius', 'bottomRightRadius']) {
    node.setBoundVariable(corner, null);
  }
  node.cornerRadius = radius;
}

function softenButton(node, state = 'Default') {
  const fills = {
    Default: ['#6760bf', '#564eb0'], Hover: ['#6b63c7', '#5b53b9'], Pressed: ['#5d56b6', '#5149a8'],
  };
  const [top, bottom] = fills[state] ?? fills.Default;
  softCorners(node, node.height / 2);
  node.fills = [gradient(top, bottom, .06)];
  node.strokes = state === 'Focus' ? [paint('Violet')] : [paint('#493f9e', .45)];
  node.strokeWeight = state === 'Focus' ? 2 : 1;
  node.strokeAlign = state === 'Focus' ? 'OUTSIDE' : 'INSIDE';
  node.effects = [
    { type: 'INNER_SHADOW', color: { ...rgb('#e3deff'), a: .22 }, offset: { x: 0, y: 1 }, radius: 1, visible: true, blendMode: 'NORMAL' },
    { type: 'DROP_SHADOW', color: { ...rgb('#362a84'), a: .17 }, offset: { x: 0, y: 2 }, radius: 5, visible: true, blendMode: 'NORMAL' },
  ];
}

function styleMark(mark) {
  softCorners(mark, mark.width * .31);
  mark.fills = [gradient('#7670ca', '#4c459e', .12)];
  mark.strokes = [paint('#f2ecff', .24)];
  for (const child of [...mark.children]) {
    if (child.name === 'down icon') child.remove();
  }
  if (!mark.children.some(child => child.name === 'dock icon')) {
    const symbolSize = Math.round(mark.width * .97);
    const offset = (mark.width - symbolSize) / 2;
    icon(mark, 'dock', offset, offset, 'White', symbolSize);
  }
}

function glass(frame, from, to, upper = .75, lower = .54, blur = 24) {
  frame.fills = [gradient(from, to, .58, upper, lower)];
  frame.strokes = [paint('Rim', .94)];
  frame.effects = [
    { type: 'BACKGROUND_BLUR', radius: blur, visible: true },
    { type: 'INNER_SHADOW', color: { ...rgb('#ffffff'), a: .82 }, offset: { x: 0, y: 1 }, radius: 1, spread: 0, visible: true, blendMode: 'NORMAL' },
    { type: 'DROP_SHADOW', color: { ...rgb('#45558b'), a: .22 }, offset: { x: 0, y: 10 }, radius: 28, spread: 0, visible: true, blendMode: 'NORMAL' },
  ];
}

function input(parent, title, placeholder, x, y, w, h = 36) {
  label(parent, title, x, y, 13, 'Ink', 'Bold');
  const node = box(parent, 'Field / ' + title, x, y + 22, w, h, 'Field', 8, 'Control');
  label(node, placeholder, 10, 9, 12, 'Muted');
  return node;
}

function shell(page, title, x, y, w = 1280, h = 760, state = 'queue') {
  const empty = state !== 'queue';
  const frame = box(page, title, x, y, w, h, 'Canvas', 0);
  frame.clipsContent = true;
  frame.fills = [
    { type: 'IMAGE', imageHash: wallpaper.hash, scaleMode: 'FILL' },
    gradient('#e9e8ff', '#ddfdfb', .45, .19, .1),
  ];
  const rail = box(frame, 'Navigation', 20, 20, 196, h - 40, 'Rail', 24, 'Rim');
  glass(rail, '#ffffff', '#e4e9ff', .88, .44, 23);
  const mark = box(rail, 'StreamDock mark', 16, 19, 34, 34, 'Brand', 10);
  styleMark(mark);
  label(rail, 'StreamDock', 58, 25, 18, 'Ink', 'Bold');
  const counts = empty ? [0, 0, 0, 0, 0, 0, 0] : [4, 1, 1, 1, 1, 0, 0];
  navigation.forEach(([name, glyph], index) => {
    const item = box(rail, name + ' navigation', 10, 81 + index * 45, 176, 42, index === 0 ? 'AccentTint' : undefined, 10, index === 0 ? 'Control' : undefined);
    icon(item, glyph, 11, 12, index === 0 ? 'Accent' : 'Muted');
    label(item, name, 41, 12, 13, index === 0 ? 'Accent' : 'Muted', 'Bold');
    const counter = box(item, name + ' count', 148, 10, 21, 22, index === 0 ? 'Surface' : 'Rail', 6);
    label(counter, String(counts[index]), 7, 4, 11, index === 0 ? 'Accent' : 'Muted', 'Bold');
  });
  icon(rail, 'gear', 20, rail.height - 74);
  label(rail, 'Settings', 47, rail.height - 74, 13, 'Muted', 'Bold');
  box(rail, 'Engine status divider', 10, rail.height - 41, 176, 1, 'Border');
  box(rail, 'Connection indicator', 20, rail.height - 25, 7, 7, state === 'offline' ? 'Error' : 'Success', 4);
  label(rail, state === 'offline' ? 'Engine offline' : 'Engine connected', 36, rail.height - 29, 11, 'Muted', 'Bold');

  const column = w - 264;
  label(frame, 'Downloads', 240, 19, 46, 'Ink', 'Bold');
  label(frame, 'Manage your queue and download history.', 241, 77, 13, 'Muted');
  button(frame, 'Batch links', w - 289, 34, 109, 'secondary', 'files');
  button(frame, 'New download', w - 171, 35, 140, 'primary', 'plus');
  const activity = box(frame, 'Live download activity', 240, 119, column, 155, 'Activity', 25, 'Rim');
  glass(activity, '#ffffff', '#e5ffff', .73, .48, 13);
  icon(activity, 'activity', 20, 23, 'ActivityLine', 17);
  label(activity, 'Download speed', 44, 22, 13, 'ActivityText', 'Bold');
  label(activity, state === 'offline' ? '—' : empty ? '0 B/s' : '7.4 MiB/s', 20, 47, 35, 'Ink', 'Bold');
  label(activity, state === 'offline' ? 'Waiting for the engine' : empty ? 'No transfers running' : 'Combined transfer speed', 20, 94, 11, 'ActivityText');
  const chartW = column - 450;
  const paths = state === 'offline' ? '' : empty
    ? '<path d="M0 79h400" fill="none" stroke="#4a4db4" stroke-width="2"/>'
    : '<path d="M0 72 22 69 48 74 74 62 105 66 130 53 155 62 185 39 212 46 239 32 265 43 295 21 323 32 351 15 379 27 400 16V82H0z" fill="#6663c3" fill-opacity=".24"/><path d="M0 72 22 69 48 74 74 62 105 66 130 53 155 62 185 39 212 46 239 32 265 43 295 21 323 32 351 15 379 27 400 16" fill="none" stroke="#4a4db4" stroke-width="2"/>';
  const chart = figma.createNodeFromSvg('<svg xmlns="http://www.w3.org/2000/svg" width="400" height="88" viewBox="0 0 400 88"><path d="M0 16h400M0 48h400M0 82h400M80 6v76M160 6v76M240 6v76M320 6v76" fill="none" stroke="#a7b3d6" stroke-dasharray="2 4"/>' + paths + '</svg>');
  chart.resize(chartW, 84);
  place(activity, chart, 'Speed chart', 180, 22);
  label(activity, 'Recent activity', 180, 105, 10, 'ActivityText');
  label(activity, 'Now', chartW + 159, 105, 10, 'ActivityText');
  const metrics = box(activity, 'Transfer counters', column - 247, 40, 227, 73, 'White', 15, 'Rim');
  metrics.fills = [paint('White', .35)];
  ['Active', 'Queued', 'Scheduled'].forEach((name, index) => {
    const pos = 14 + index * 72;
    if (index) box(metrics, name + ' separator', pos - 10, 5, 1, 63, 'Border');
    label(metrics, name, pos, 14, 11, 'ActivityText');
    label(metrics, state === 'offline' ? '—' : !empty && index !== 1 ? '1' : '0', pos, 31, 23, 'Ink', 'Bold');
  });

  const queue = box(frame, 'Queue', 240, 291, column, h - 311, 'Surface', 24, 'Rim');
  glass(queue, '#ffffff', '#e4f7fc', .66, .46, 26);
  queue.clipsContent = true;
  label(queue, 'Transfer queue', 17, 16, 18, 'Ink', 'Bold');
  label(queue, empty ? '0 downloads' : '4 downloads', column - 96, 20, 11, 'Muted', 'Bold');
  const search = box(queue, 'Search', 16, 49, column - 511, 36, 'Field', 9, 'Control');
  icon(search, 'search', 10, 9);
  label(search, 'Search by file or source', 36, 9, 13, 'Muted');
  button(queue, 'All file types', column - 486, 48, 142, 'secondary', 'filter');
  button(queue, 'Queue order', column - 336, 48, 121);
  button(queue, 'Queue actions', column - 207, 48, 144, 'secondary', 'more');
  const detailsToggle = box(queue, 'Toggle transfer details', column - 55, 48, 38, 38, 'Surface', 9, 'Control');
  icon(detailsToggle, 'panel', 10, 9, empty ? 'Muted' : 'Accent', 18);
  box(queue, 'Queue toolbar divider', 0, 97, column, 1, 'Border');
  const footer = queue.height - 38;
  box(queue, 'Queue footer divider', 0, footer, column, 1, 'Border');
  label(queue, empty ? state === 'offline' ? 'Connecting to StreamDock' : '0 of 0 downloads' : '4 of 4 downloads', 15, footer + 12, 11, 'Muted');
  icon(queue, 'link', column - 157, footer + 11, 'Muted', 15);
  label(queue, 'Drop a link anywhere', column - 132, footer + 12, 11, 'Muted');
  if (empty) {
    const middle = column / 2;
    const tile = box(queue, 'Queue state icon', middle - 29, 174, 58, 58, 'AccentTint', 17, 'Control');
    icon(tile, 'tray', 14, 14, 'Accent', 30);
    const title = state === 'offline' ? 'Download engine unavailable' : 'Your queue is ready';
    const prompt = state === 'offline' ? 'Reconnect to load your downloads.' : 'Paste a direct download link or drag one here to get started.';
    const heading = label(queue, title, 0, 244, 20, 'Ink', 'Bold');
    heading.x = middle - heading.width / 2;
    const caption = label(queue, prompt, 0, 275, 13, 'Muted');
    caption.x = middle - caption.width / 2;
    button(queue, state === 'offline' ? 'Reconnect' : 'Add a link', middle - 58, 305, 116, state === 'offline' ? 'secondary' : 'primary', 'link');
    return frame;
  }
  fillQueue(queue, column, footer);
  return frame;
}

function fillQueue(queue, width, footer) {
  const tableW = width - 237;
  const header = box(queue, 'Column headers', 0, 98, tableW, 36, 'Rail');
  const columns = [17, tableW - 375, tableW - 269, tableW - 174, tableW - 98];
  ['File name', 'Status', 'Progress', 'Speed', 'Time'].forEach((name, i) => label(header, name, columns[i], 10, 11, 'Muted', 'Bold'));
  const rows = [
    ['studio-assets.zip', 'assets.example.com · 1.2 GiB', 'Downloading', '62%', 62, '7.4 MiB/s', '1m 5s', 'Accent', 'AccentTint', 'archive'],
    ['reference-clips.mp4', 'media.example.com · 486 MiB', 'Scheduled', '0%', 0, '—', 'In 3h 5m', 'Blue', 'BlueTint', 'files'],
    ['desktop-tools.msi', 'tools.example.com · 93 MiB', 'Paused', '28%', 28, '—', '—', 'Warning', 'WarningTint', 'archive'],
    ['release-notes.pdf', 'docs.example.com · 4.8 MiB', 'Completed', '100%', 100, '—', '11s', 'Success', 'SuccessTint', 'files'],
  ];
  rows.forEach(([name, info, state, progress, percent, speed, time, tone, tint, glyph], i) => {
    const row = box(queue, 'Transfer / ' + name, 0, 135 + i * 57, tableW, 57, i === 0 ? 'AccentTint' : undefined);
    box(row, 'Row separator', 0, 56, tableW, 1, 'Border');
    if (i === 0) row.fills = [paint('Accent', .12)];
    const file = box(row, 'File type', 17, 11, 34, 34, i === 0 ? 'VioletTint' : tint, 9, 'Control');
    icon(file, glyph, 8, 8, i === 0 ? 'Violet' : tone);
    label(row, name, 59, 12, 13, 'Ink', 'Bold');
    label(row, info, 59, 33, 10, 'Muted');
    const status = box(row, state + ' badge', columns[1], 20, state === 'Downloading' ? 92 : 73, 20, tint, 10);
    label(status, state, 7, 3, 10, tone, 'Bold');
    label(row, progress, columns[2], 13, 11, 'Ink', 'Bold');
    box(row, 'Progress track', columns[2], 34, 76, 5, 'Border', 3);
    if (percent) box(row, 'Progress value', columns[2], 34, 76 * percent / 100, 5, 'Accent', 3);
    label(row, speed, columns[3], 22, 11, 'Muted');
    label(row, time, columns[4], 21, 11, 'Muted');
    const action = box(row, 'Transfer action', tableW - 37, 13, 29, 29, 'Rail', 8, 'Border');
    icon(action, ['pause', 'pause', 'down', 'folder'][i], 7, 7, 'Ink', 15);
  });
  const details = box(queue, 'Transfer details', tableW, 98, 237, footer - 98, 'Surface', 0, 'Border');
  details.fills = [paint('White', .3)];
  label(details, 'Transfer details', 14, 12, 13, 'Ink', 'Bold');
  icon(details, 'panel', 208, 10, 'Muted', 16);
  box(details, 'Details divider', 0, 38, 237, 1, 'Border');
  label(details, rows[0][0], 15, 56, 17, 'Ink', 'Bold');
  label(details, 'Downloading', 15, 86, 11, 'Accent', 'Bold');
  label(details, '762 MiB of 1.2 GiB', 15, 116, 11, 'Muted');
  label(details, '62%', 192, 116, 11, 'Ink', 'Bold');
  box(details, 'Progress track', 15, 139, 207, 6, 'Border', 3);
  box(details, 'Progress value', 15, 139, 136, 6, 'Accent', 3);
  [['Method', 'Segmented'], ['Source', 'assets.example.com'], ['Time remaining', '1m 5s'], ['Destination', 'Downloads']].forEach(([name, value], i) => {
    label(details, name, 15, 169 + i * 25, 10, 'Ink', 'Bold');
    label(details, value, 109, 169 + i * 25, 10, 'Muted');
  });
  button(details, 'Pause', 15, details.height - 50, 97, 'primary', 'pause');
  button(details, 'Folder', 119, details.height - 50, 100, 'secondary', 'folder');
}

function dialog(page, kind, x, y) {
  const variants = {
    single: ['New download', 'Review the link and destination before queueing.', 'link', 452],
    batch: ['Batch download', 'Review duplicates and invalid links before queueing.', 'files', 476],
    settings: ['Settings', 'Manage transfer limits and where files are saved.', 'gear', 410],
    folders: ['Settings', 'Manage transfer limits and where files are saved.', 'gear', 436],
    verify: ['Verify file', 'release-notes.pdf', 'shield', 246],
    cancel: ['Cancel download?', 'studio-assets.zip', 'alert', 216],
    remove: ['Remove from history?', 'release-notes.pdf', 'alert', 216],
  };
  const [title, prompt, glyph, height] = variants[kind];
  const frame = box(page, kind === 'folders' ? 'Settings / Automatic folders' : title, x, y, 535, height, 'Surface', 24, 'Rim');
  glass(frame, '#ffffff', '#e6f8fc', .91, .8, 23);
  frame.clipsContent = true;
  const badge = box(frame, 'Dialog icon', 18, 17, 37, 37, 'AccentTint', 10);
  icon(badge, glyph, 8, 8, 'Accent', 21);
  label(frame, title, 67, 16, 21, 'Ink', 'Bold');
  label(frame, prompt, 67, 47, 13, 'Muted');
  icon(frame, 'close', 493, 23, 'Muted', 19);
  box(frame, 'Header divider', 0, 76, 535, 1, 'Border');
  const footer = box(frame, 'Dialog actions', 0, height - 62, 535, 62, 'Rail', 0, 'Border');
  if (kind === 'single' || kind === 'batch') {
    input(frame, kind === 'single' ? 'Download link' : 'Download links', kind === 'single' ? 'https://example.com/file.zip' : 'Paste one direct link per line', 19, 93, 497, kind === 'single' ? 36 : 70);
    if (kind === 'single') {
      const urlField = frame.children.find(node => node.name === 'Field / Download link');
      urlField.resize(398, 36);
      button(frame, 'Paste', 423, 115, 93, 'secondary', 'files');
      input(frame, 'File name  Optional', 'Use the name from the link', 19, 158, 497);
    }
    input(frame, 'Save to', 'Downloads', 19, kind === 'single' ? 223 : 197, 399);
    button(frame, 'Browse', 423, kind === 'single' ? 244 : 218, 93, 'secondary', 'folder');
    const methodY = kind === 'single' ? 291 : 265;
    label(frame, 'Download method', 19, methodY, 13, 'Ink', 'Bold');
    ['Normal', 'Segmented', 'Auto'].forEach((method, i) => {
      const entry = box(frame, method + ' method', 19 + i * 168, methodY + 23, 159, 35, i ? 'Field' : 'AccentTint', 8, 'Control');
      label(entry, method, 12, 9, 13, i ? 'Ink' : 'Accent', 'Bold');
    });
    box(frame, 'Schedule checkbox', 19, methodY + 69, 14, 14, 'Field', 4, 'Control');
    label(frame, 'Schedule for later', 41, methodY + 68, 13, 'Ink', 'Bold');
    button(footer, 'Cancel', 292, 11, 75);
    button(footer, kind === 'single' ? 'Start download' : 'Queue links', 376, 11, 140, 'primary', 'plus');
    if (kind === 'batch') {
      label(frame, '2 ready to queue · 1 duplicate', 19, 371, 12, 'Muted', 'Bold');
      button(footer, 'Preview links', 19, 11, 115);
    }
  } else if (kind === 'settings' || kind === 'folders') {
    button(frame, 'Limits', 19, 92, 77, kind === 'settings' ? 'primary' : 'secondary');
    button(frame, 'Automatic folders', 104, 92, 144, kind === 'folders' ? 'primary' : 'secondary');
    if (kind === 'settings') {
      input(frame, 'Active downloads', '2', 19, 147, 243);
      input(frame, 'Connections per download', '6', 273, 147, 243);
      input(frame, 'Connections per host', '6', 19, 213, 243);
      input(frame, 'Speed limit (KiB/s)', '0', 273, 213, 243);
      label(frame, 'Open connections', 19, 294, 13, 'Ink', 'Bold');
      label(frame, 'No open connections.', 19, 317, 12, 'Muted');
    } else {
      ['Archives', 'Videos', 'Documents', 'Installers'].forEach((name, index) => {
        input(frame, name, 'Choose a folder', 19, 146 + index * 55, 397, 31);
        button(frame, 'Browse', 423, 166 + index * 55, 93, 'secondary', 'folder');
      });
    }
    button(footer, 'Cancel', 292, 11, 75);
    button(footer, 'Save settings', 376, 11, 140, 'primary', 'check');
  } else if (kind === 'verify') {
    input(frame, 'Expected SHA-256 checksum', 'Paste the publisher’s 64-character checksum', 19, 96, 497);
    button(footer, 'Close', 276, 11, 75);
    button(footer, 'Check SHA-256', 361, 11, 155, 'primary', 'shield');
  } else {
    label(frame, kind === 'cancel' ? 'Partial download data will be cleared.' : 'Any completed file stays on disk.', 19, 100, 13, 'Muted');
    button(footer, kind === 'cancel' ? 'Keep download' : 'Keep record', 225, 11, 132);
    const danger = button(footer, kind === 'cancel' ? 'Cancel download' : 'Remove record', 365, 11, 151, 'primary');
    softCorners(danger, 11);
    danger.effects = [];
    danger.fills = [paint('Error')];
    danger.strokes = [paint('Error')];
  }
  return frame;
}

function foundations(page, x, y) {
  const frame = box(page, 'Material and components', x, y, 1280, 610, 'Surface', 20, 'Border');
  glass(frame, '#ffffff', '#d7e4ff', .94, .85);
  label(frame, 'Frosted glass foundations', 28, 25, 31, 'Ink', 'Bold');
  const samples = ['Canvas', 'Surface', 'Activity', 'Field', 'Accent', 'AccentTint', 'Ink', 'Muted', 'Success', 'Error'];
  samples.forEach((name, index) => {
    const left = 28 + index * 122;
    box(frame, name + ' swatch', left, 87, 107, 53, name, 8, 'Control');
    label(frame, name, left, 149, 13, 'Ink', 'Bold');
    label(frame, palette[name], left, 171, 11, 'Muted');
  });
  label(frame, 'Downloads', 28, 218, 43, 'Ink', 'Bold');
  label(frame, 'Transfer queue', 290, 239, 18, 'Ink', 'Bold');
  label(frame, 'Search by file or source', 481, 243, 13, 'Muted');
  label(frame, 'Action states', 28, 305, 18, 'Ink', 'Bold');
  const variants = ['Default', 'Hover', 'Pressed', 'Focus', 'Disabled'].map((state, index) => {
    const example = button(frame, 'New download', 28 + index * 172, 350, 148, 'primary', 'plus');
    softenButton(example, state);
    if (state === 'Disabled') example.opacity = .48;
    const component = figma.createComponentFromNode(example);
    component.name = 'State=' + state;
    label(frame, state, 28 + index * 172, 422, 12, 'Muted');
    return component;
  });
  const set = figma.combineAsVariants(variants, frame);
  set.name = 'Primary button';
  label(frame, 'Transfer statuses', 28, 472, 18, 'Ink', 'Bold');
  [['Downloading', 'Accent', 'AccentTint'], ['Scheduled', 'Blue', 'BlueTint'],
    ['Completed', 'Success', 'SuccessTint'], ['Paused', 'Warning', 'WarningTint'], ['Failed', 'Error', 'ErrorTint']]
    .forEach(([state, text, fill], i) => {
      const badge = box(frame, 'Status / ' + state, 28 + i * 110, 512, 101, 27, fill, 13, 'Border');
      const caption = label(badge, state, 0, 5, 12, text, 'Bold');
      caption.x = (badge.width - caption.width) / 2;
    });
}

function extension(page, x, y) {
  const frame = box(page, 'Browser extension', x, y, 320, 232, 'Surface', 12, 'Control');
  glass(frame, '#f7f7ff', '#bcecf1', .95, .86);
  frame.clipsContent = true;
  const mark = box(frame, 'Brand mark', 20, 17, 28, 28, 'Brand', 8);
  styleMark(mark);
  label(frame, 'StreamDock', 57, 18, 19, 'Ink', 'Bold');
  box(frame, 'Header divider', 0, 59, 320, 1, 'Border');
  label(frame, 'Offer StreamDock for downloads', 20, 81, 14, 'Ink', 'Bold');
  const toggle = box(frame, 'Browser offer switch', 262, 77, 38, 22, 'Accent', 11);
  box(toggle, 'Switch thumb', 20, 4, 14, 14, 'AccentInk', 8);
  label(frame, 'Your browser keeps downloading until you', 20, 113, 13, 'Muted');
  label(frame, 'choose StreamDock. Confirm the destination', 20, 133, 13, 'Muted');
  label(frame, 'in the desktop app.', 20, 153, 13, 'Muted');
  box(frame, 'Footer divider', 0, 180, 320, 1, 'Border');
  label(frame, 'Right-click a link to download with StreamDock.', 20, 194, 12, 'Muted');
}

function applyTranslucency(section) {
  for (const surface of section.findAll(node => node.type === 'FRAME')) {
    switch (surface.name) {
      case 'Transfer / studio-assets.zip': surface.fills = [paint('Accent', .12)]; break;
      case 'Transfer details': surface.fills = [paint('White', .3)]; break;
      case 'Transfer counters': surface.fills = [paint('White', .35)]; break;
      case 'Modal backdrop': surface.fills = [paint('Ink', .19)]; break;
      default:
        if (surface.name.startsWith('Button / ') && surface.fills.length === 1) {
          const [fill] = surface.fills;
          if (fill.type === 'SOLID' && fill.opacity === .61) surface.fills = [paint('White', .61)];
        }
    }
  }
}

async function loadFonts() {
  const fonts = await figma.listAvailableFontsAsync();
  const usable = (family, style) => fonts.some(entry => entry.fontName.family === family && entry.fontName.style === style);
  const family = usable('Manrope', 'Regular') && usable('Manrope', 'Bold') ? 'Manrope' : 'Inter';
  for (const weight of ['Regular', 'Bold']) {
    font[weight] = { family, style: weight };
    await figma.loadFontAsync(font[weight]);
  }

}

function captionSample(section) {
  const sample = box(section, 'Windows title bar and app icon', 2360, 1492, 1280, 82, 'Canvas');
  sample.clipsContent = true;
  const start = box(sample, 'Workspace transition', 0, 29, 1280, 53);
  start.fills = [gradient('#dae2fa', '#b8c8f3', .2)];
  const caption = box(sample, 'Native caption', 0, 0, 1280, 29, '#dae2fa');
  const mark = box(caption, 'Window icon', 6, 5, 18, 18, 'Brand');
  styleMark(mark);
  label(caption, 'StreamDock', 31, 6, 13);
  [['minimize', 1162], ['maximize', 1207], ['close', 1252]].forEach(([name, x]) => icon(caption, name, x, 8, 'Ink', 13));
}

function polishControls(section) {
  const marks = section.findAll(item => item.type === 'FRAME' && ['StreamDock mark', 'Brand mark'].includes(item.name));
  for (const mark of marks) styleMark(mark);

  const controls = section.findAll(item => item.type === 'COMPONENT' || (item.type === 'FRAME' && item.name.startsWith('Button / ')));
  for (const node of controls) {
    if (node.name.startsWith('Button / ') && node.fills[0]?.type === 'GRADIENT_LINEAR') softenButton(node);
    if (node.type === 'COMPONENT' && node.parent?.name === 'Primary button') {
      softenButton(node, node.name.split('=')[1]);
    }
  }
  if (!section.children.some(node => node.name === 'Windows title bar and app icon')) captionSample(section);
}

async function build(bytes, screens) {
  wallpaper = figma.createImage(bytes);
  await loadFonts();

  const core = figma.variables.createVariableCollection('StreamDock Frosted / Core colors');
  const collection = figma.variables.createVariableCollection('StreamDock Frosted / Color system');
  collection.renameMode(collection.defaultModeId, 'Light');
  for (const [name, token] of Object.entries(palette)) {
    const primitive = figma.variables.createVariable(name, core, 'COLOR');
    primitive.setValueForMode(core.defaultModeId, rgb(token));
    const variable = figma.variables.createVariable(roles[name], collection, 'COLOR');
    variable.setValueForMode(collection.defaultModeId, figma.variables.createVariableAlias(primitive));
    colors.set(name, variable);
  }

  for (const [title, store, values, scope] of [
    ['Radii', radii, [0, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 15, 16, 17, 19, 20, 24, 25], 'CORNER_RADIUS'],
    ['Spacing', spacing, [6, 8], 'GAP'],
  ]) {
    const tokens = figma.variables.createVariableCollection('StreamDock Frosted / ' + title);
    for (const value of values) {
      const variable = figma.variables.createVariable(String(value), tokens, 'FLOAT');
      variable.setValueForMode(tokens.defaultModeId, value);
      variable.scopes = [scope];
      store.set(value, variable);
    }
  }

  for (const [weight, sizes] of [['Regular', [10, 11, 12, 13, 14]], ['Bold', [10, 11, 12, 13, 14, 17, 18, 19, 20, 21, 23, 31, 35, 46]]]) {
    for (const size of sizes) {
      const style = figma.createTextStyle();
      const role = size >= 30 ? 'Display' : size >= 17 ? 'Title' : size >= 13 ? 'Body' : 'Caption';
      style.name = 'StreamDock Frosted/' + role + '/' + size + ' ' + weight;
      style.fontName = font[weight];
      style.fontSize = size;
      styles.set(size + '/' + weight, style);
    }
  }

  const section = figma.createSection();
  section.name = 'StreamDock / Frosted glass';
  screens.appendChild(section);
  section.x = 0;
  section.y = Math.max(0, ...screens.children.filter(node => node.id !== section.id).map(node => node.y + node.height)) + 120;
  section.resizeWithoutConstraints(5336, 1950);
  section.fills = [paint('Canvas')];
  section.setPluginData('paint-version', '3');
  const dashboard = shell(section, 'Frosted glass / Transfer queue', 32, 32);
  shell(section, 'Frosted glass / First run', 1360, 32, 1280, 760, 'empty');
  shell(section, 'Frosted glass / Disconnected', 2688, 32, 1280, 760, 'offline');
  const dialogScreen = shell(section, 'Frosted glass / Modal in context', 4016, 32);
  const scrim = box(dialogScreen, 'Modal backdrop', 0, 0, 1280, 760, 'Ink');
  scrim.fills = [paint('Ink', .19)];
  scrim.effects = [{ type: 'BACKGROUND_BLUR', radius: 8, visible: true }];
  dialog(dialogScreen, 'single', 372, 150);
  const kinds = ['single', 'batch', 'settings', 'folders', 'verify', 'cancel', 'remove'];
  kinds.forEach((kind, i) => dialog(section, kind, 32 + (i % 4) * 570, 842 + Math.floor(i / 4) * 525));
  extension(section, 1742, 1367);
  foundations(section, 2360, 842);
  captionSample(section);
  await Promise.all(styling);
  screens.selection = [dashboard];
  figma.viewport.scrollAndZoomIntoView(screens.selection);
  figma.closePlugin('StreamDock frosted glass created.');
}

async function start() {
  const screens = figma.root.children.find(page => page.name === 'StreamDock · Glass screens') ?? figma.currentPage;
  await figma.setCurrentPageAsync(screens);
  const previous = screens.children.find(node => node.name === 'StreamDock / Frosted glass');
  if (previous) {
    const version = previous.getPluginData('paint-version');
    if (version !== '3') {
      if (version !== '2') applyTranslucency(previous);
      await loadFonts();
      polishControls(previous);
      previous.setPluginData('paint-version', '3');
    }
    screens.selection = [previous.children[0]];
    figma.viewport.scrollAndZoomIntoView(screens.selection);
    figma.closePlugin('StreamDock frosted glass is ready.');
    return;
  }

  figma.showUI(`
  <style>
    body { margin: 20px; color: #18243c; background: #f1f3fc; font: 13px/1.5 system-ui, sans-serif; }
    label { display: block; font-weight: 700; margin-bottom: 8px; }
    input { width: 100%; }
  </style>
  <label for="wallpaper">Choose StreamDock’s crystal.jpg wallpaper</label>
  <input id="wallpaper" type="file" accept="image/jpeg,image/png">
  <script>
    document.querySelector('input').addEventListener('change', async event => {
      const [file] = event.target.files;
      if (file) parent.postMessage({ pluginMessage: { wallpaper: new Uint8Array(await file.arrayBuffer()) } }, '*');
    });
  </script>
`, { width: 365, height: 108, title: 'StreamDock frosted glass' });

  figma.ui.onmessage = ({ wallpaper }) => {
    if (wallpaper) build(new Uint8Array(wallpaper), screens).catch(error => figma.closePlugin(error.message));
  };
}

start().catch(error => figma.closePlugin(error.message));
