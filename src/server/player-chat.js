'use strict';

const CHANNELS = new Set(['world', 'local', 'faction', 'group', 'clan']);
const MAX_MESSAGE_LENGTH = 240;
const LOCAL_RADIUS = 45;
const MAX_CUSTOM_CHANNEL_NAME_LENGTH = 24;
const RESERVED_CHANNEL_NAMES = new Set([...CHANNELS, 'system']);

function cleanChatText(value) {
  return String(value ?? '')
    .replace(/[\u0000-\u001f\u007f<>]/g, ' ')
    .replace(/\s+/g, ' ')
    .trim()
    .slice(0, MAX_MESSAGE_LENGTH);
}

function chatChannel(value) {
  const channel = String(value || '').trim().toLowerCase();
  return CHANNELS.has(channel) ? channel : '';
}

function customChannelName(value) {
  const name = String(value ?? '').normalize('NFKC').replace(/\s+/g, ' ').trim();
  if (name.length < 3 || name.length > MAX_CUSTOM_CHANNEL_NAME_LENGTH ||
      !/^[\p{L}\p{N} _-]+$/u.test(name) ||
      RESERVED_CHANNEL_NAMES.has(name.toLowerCase())) return '';
  return name;
}

function customChannelId(value) {
  const raw = String(value ?? '');
  if (!raw.startsWith('custom:')) return '';
  const name = customChannelName(raw.slice(7));
  return name && raw === `custom:${name.toLowerCase()}` ? raw : '';
}

function chatScope(player, channel) {
  if (!player) return '';
  switch (channel) {
    case 'world': return 'world';
    case 'local': return String(player.roomId || '');
    case 'faction': return String(player.worldFactionId || player.factionId ||
      player.territoryFaction?.factionId || '');
    case 'group': return String(player.attachedPartyId || '');
    case 'clan': return String(player.chatClanId || player.socialState?.clan?.id || '');
    default: return '';
  }
}

function chatRecipients(sender, players, channel) {
  const scope = chatScope(sender, channel);
  if (!scope || !CHANNELS.has(channel)) return [];
  return [...players].filter(receiver => {
    if (!receiver || !receiver.id || chatScope(receiver, channel) !== scope) return false;
    if (channel !== 'local') return true;
    const dx = Number(receiver.x) - Number(sender.x);
    const dz = Number(receiver.z) - Number(sender.z);
    return Number.isFinite(dx) && Number.isFinite(dz)
      && dx * dx + dz * dz <= LOCAL_RADIUS * LOCAL_RADIUS;
  });
}

module.exports = { cleanChatText, chatChannel, chatScope, chatRecipients,
  customChannelName, customChannelId, MAX_MESSAGE_LENGTH, LOCAL_RADIUS,
  MAX_CUSTOM_CHANNEL_NAME_LENGTH };
