using BlueChat.MediaNode;

// The media node (spec §6.5, docs/00 D33). Environment: BC_MEDIA_NODE_ID, BC_MEDIA_PUBLIC_IP, BC_MEDIA_UDP_PORT,
// BC_MEDIA_TCP_PORT, BC_MEDIA_TICKET_KEYS_URL, BC_WEB_URL; ASPNETCORE_URLS for the signalling port.
var app = MediaNodeApp.Build(args);
await app.RunAsync();
