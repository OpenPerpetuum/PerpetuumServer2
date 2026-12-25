# Exploração de artefatos e relíquias

Perpetuum tem duas atividades de exploração diferentes: artefatos encontrados com um geoscanner e vinculados a um personagem, e relíquias visíveis que surgem nas zonas e podem ser reivindicadas por jogadores próximos. Os tipos exatos de artefato e relíquia, os espólios e a configuração de surgimento dependem dos dados atuais do jogo.

## Escaneamento de artefatos

Um artefato pertence a um personagem em uma zona específica. Durante o escaneamento, artefatos persistentes são gerados para esse personagem conforme necessário, usando os tipos configurados para a zona. Algumas missões também criam artefatos temporários para um objetivo ativo na zona de destino.

A carga de escaneamento de artefatos e o geoscanner equipado determinam o alcance efetivo; modificadores do robô podem afetar esse alcance. A precisão do escaneamento afeta o quanto a posição estimada do artefato é precisa. O escaneamento informa artefatos dentro do alcance, mas resultados distantes são estimativas, não posições exatas. Aproxime-se da estimativa e escaneie novamente. Quando o artefato está próximo o bastante, o escaneamento o resolve e o consome; então um contêiner de espólio é criado na posição dele.

Alguns tipos de artefato têm uma presença de NPC configurada. Resolver um desses artefatos pode fazer NPCs hostis surgirem e atacarem o jogador que o descobriu; esteja preparado para lutar. O espólio é selecionado de uma tabela específica do tipo, com rolagens de chance e quantidade. A tabela também pode exigir uma quantidade mínima de itens gerados. Um item específico não é garantido. Consulte os dados estruturados de origem de itens para ver os possíveis espólios de um tipo de artefato.

## Caça a relíquias

Relíquias são objetos visíveis nas zonas, marcados por feixes de luz e disponíveis a jogadores próximos. Quando um jogador chega ao alcance de interação, a relíquia é consumida e o espólio é entregue em um contêiner; cada relíquia só pode ser reivindicada por um jogador.

Os dados de cada zona configuram a capacidade de relíquias, o intervalo de reaparecimento e os tipos de relíquia ponderados. Um tipo pode usar uma posição configurada ou uma posição aleatória válida e transitável. O servidor aplica uma variação aleatória ao intervalo configurado; portanto, não há uma localização universal nem um temporizador global de reaparecimento garantido. Na implementação atual do servidor, uma relíquia comum pode permanecer por até três dias; uma relíquia SAP de posto avançado tem duração máxima de doze horas.

O espólio de relíquias vem de uma tabela específica do tipo, com rolagens de chance e quantidade. Os possíveis itens estão nos dados estruturados de origem de itens; a presença de um item na tabela não garante que ele apareça em toda relíquia. As posições e a disponibilidade atuais das relíquias são dados ao vivo da zona e não fazem parte desta fonte estática de conhecimento.
