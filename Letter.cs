using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = System.Random;

namespace PostalExpansion
{
	internal static class LetterMissions
	{
		internal static bool TryGetDefinition(
			Mission mission,
			out LetterMissionDefinition definition)
		{
			return AnonymousLetterMissions.TryGetDefinition(mission, out definition) ||
				RegisteredLetterMissions.TryGetDefinition(mission, out definition);
		}

		internal static void MissionDelivered(Mission mission)
		{
			AnonymousLetterMissions.MissionDelivered(mission);
			RegisteredLetterMissions.MissionDelivered(mission);
		}

		internal static int GetFixedGoldReward(Mission mission)
		{
			return AnonymousLetterMissions.TryGetDefinition(mission, out _)
				? AnonymousLetterMissions.FixedGoldReward
				: RegisteredLetterMissions.FixedGoldReward;
		}

		internal static float GetReputationMultiplier(Mission mission)
		{
			return AnonymousLetterMissions.TryGetDefinition(mission, out _)
				? AnonymousLetterMissions.ReputationMultiplier
				: RegisteredLetterMissions.ReputationMultiplier;
		}

		internal static int GetSeverelyLatePenalty(Mission mission)
		{
			return AnonymousLetterMissions.TryGetDefinition(mission, out _)
				? AnonymousLetterMissions.SeverelyLatePenalty
				: RegisteredLetterMissions.SeverelyLatePenalty;
		}
	}

	internal sealed class LetterMissionDefinition
	{
		private readonly List<LetterLine> lines = new List<LetterLine>();
		private List<LetterLine> hideoutLines;

		internal LetterMissionDefinition(
			string id,
			bool anonymous,
			int destinationPortIndex,
			string destinationPortName,
			Vector3 localPosition,
			Vector3 localEulerAngles,
			Vector3 triggerSize,
			float distanceToOffice,
			LetterDeliveryWindow deliveryWindow,
			int[] spawnPortIndices,
			string locationDescription)
		{
			Id = id;
			Anonymous = anonymous;
			DestinationPortIndex = destinationPortIndex;
			DestinationPortName = destinationPortName;
			LocalPosition = localPosition;
			LocalEulerAngles = localEulerAngles;
			TriggerSize = triggerSize;
			DistanceToOffice = distanceToOffice;
			DeliveryWindow = deliveryWindow;
			SpawnPortIndices = spawnPortIndices;
			LocationDescription = locationDescription;
		}

		internal string Id { get; }
		internal bool Anonymous { get; }
		internal string DestinationPortName { get; }
		internal int DestinationPortIndex { get; }
		internal Vector3 LocalPosition { get; }
		internal Vector3 LocalEulerAngles { get; }
		internal Vector3 TriggerSize { get; }
		internal LetterDeliveryWindow DeliveryWindow { get; }
		internal int[] SpawnPortIndices { get; }
		internal string LocationDescription { get; }
		internal float DistanceToOffice { get; }
		internal bool HangsUnderPort => Anonymous;
		internal bool UseDeliveryLocationForRoute => Anonymous;
		internal bool ShowDeliveryCoordinates => Anonymous;
		internal bool HideDestination => Anonymous;

		internal void AddLine(bool hideout, int[] origins, string text)
		{
			if (hideout && hideoutLines == null)
			{
				hideoutLines = new List<LetterLine>();
			}

			(hideout ? hideoutLines : lines).Add(new LetterLine(origins, text));
		}

		internal bool HasLines(bool hideout)
		{
			return hideout ? hideoutLines != null : lines.Count > 0;
		}

		internal bool Says(bool hideout, int origin)
		{
			return Say(hideout ? hideoutLines : lines, origin) != null;
		}

		internal string GetDeliveryDialogue(Mission mission)
		{
			int origin = mission?.originPort?.portIndex ?? -1;
			string said = hideoutLines != null && VanillaQuestState.IsHideoutQuestComplete()
				? Say(hideoutLines, origin)
				: null;
			return said ?? Say(lines, origin) ?? UnexpectedOrigin(mission);
		}

		private static string Say(List<LetterLine> from, int origin)
		{
			if (from != null)
			{
				foreach (LetterLine line in from)
				{
					if (line.Origins == null || Array.IndexOf(line.Origins, origin) >= 0)
					{
						return line.Text;
					}
				}
			}

			return null;
		}

		private string UnexpectedOrigin(Mission mission)
		{
			Port origin = mission?.originPort;
			string originDescription = origin != null
				? origin.GetPortName() + " (" + origin.portIndex + ")"
				: "missing origin";

			Debug.LogWarning(
				"Postal Expansion: letter mission " + Id +
				" received unexpected origin " + originDescription + ".");
			return string.Empty;
		}

		private readonly struct LetterLine
		{
			internal LetterLine(int[] origins, string text)
			{
				Origins = origins;
				Text = text;
			}

			internal int[] Origins { get; }
			internal string Text { get; }
		}
	}

	internal static class LetterMissionDefinitions
	{
		private const string TableName = "PostalExpansion.Data.letters.csv";

		private static readonly string[] Headers =
		{
			"spot,id,kind,port,name,x,y,z,turnx,turny,turnz,size,office,from,to,hours,origins,place",
			"line,origins,text",
			"hideout,origins,text"
		};

		private static readonly List<LetterMissionDefinition> RegisteredSpots =
			new List<LetterMissionDefinition>();
		private static readonly List<LetterMissionDefinition> AnonymousSpots =
			new List<LetterMissionDefinition>();
		private static readonly IReadOnlyList<LetterMissionDefinition> Definitions = Load();

		internal static IReadOnlyList<LetterMissionDefinition> All => Definitions;
		internal static IReadOnlyList<LetterMissionDefinition> Registered => RegisteredSpots;
		internal static IReadOnlyList<LetterMissionDefinition> Anonymous => AnonymousSpots;

		private static IReadOnlyList<LetterMissionDefinition> Load()
		{
			var ids = new HashSet<string>(StringComparer.Ordinal);
			LetterMissionDefinition spot = null;
			int spotLine = 0;
			using (Stream stream = typeof(LetterMissionDefinitions).Assembly.GetManifestResourceStream(TableName))
			{
				if (stream == null)
				{
					throw new InvalidDataException("Postal Expansion: " + TableName + " is not in the DLL.");
				}

				using (var reader = new StreamReader(stream))
				{
					int line = 0;
					foreach (string header in Headers)
					{
						line++;
						if (reader.ReadLine() != header)
						{
							throw Bad(line, "the header is not " + header);
						}
					}

					for (string text = reader.ReadLine(); text != null; text = reader.ReadLine())
					{
						line++;
						if (text.Length == 0)
						{
							continue;
						}

						int comma = text.IndexOf(',');
						string kind = comma < 0 ? text : text.Substring(0, comma);
						if (kind == "spot")
						{
							Finish(spot, spotLine);
							spot = ParseSpot(text, line);
							spotLine = line;
							if (!ids.Add(spot.Id))
							{
								throw Bad(line, "the spot " + spot.Id + " has two rows");
							}

							(spot.Anonymous ? AnonymousSpots : RegisteredSpots).Add(spot);
						}
						else if (kind == "line" || kind == "hideout")
						{
							if (spot == null)
							{
								throw Bad(line, "it comes before any spot row");
							}

							ParseLine(spot, kind == "hideout", text, line);
						}
						else
						{
							throw Bad(line, "the row kind " + kind + " is unknown");
						}
					}
				}
			}

			Finish(spot, spotLine);
			var all = new List<LetterMissionDefinition>(RegisteredSpots);
			all.AddRange(AnonymousSpots);
			return all.AsReadOnly();
		}

		private static LetterMissionDefinition ParseSpot(string text, int line)
		{
			string[] cells = text.Split(new[] { ',' }, 18);
			if (cells.Length != 18)
			{
				throw Bad(line, "it has " + cells.Length + " cells, not 18");
			}

			bool anonymous = cells[2] == "Anonymous";
			if (!anonymous && cells[2] != "Registered")
			{
				throw Bad(line, "the kind " + cells[2] + " is not Registered or Anonymous");
			}

			if (cells[1].Length == 0 || !int.TryParse(cells[3], out int port) || port < 0 || cells[4].Length == 0)
			{
				throw Bad(line, "it has no id, port number or port name");
			}

			if (cells[15].Length == 0 || cells[17].Length == 0)
			{
				throw Bad(line, "it has no hours or place");
			}

			if (anonymous == (cells[12].Length == 0))
			{
				throw Bad(line, anonymous ? "an Anonymous spot needs its office distance" : "a Registered spot takes no office distance");
			}

			var position = new Vector3(Number(cells[5], line), Number(cells[6], line), Number(cells[7], line));
			var turn = new Vector3(Number(cells[8], line), Number(cells[9], line), Number(cells[10], line));
			float size = Number(cells[11], line);
			if (size <= 0f)
			{
				throw Bad(line, "the size is not above 0");
			}

			float office = anonymous
				? Number(cells[12], line)
				: new Vector2(position.x, position.z).magnitude;
			var window = new LetterDeliveryWindow(Number(cells[13], line), Number(cells[14], line), cells[15]);
			return new LetterMissionDefinition(
				cells[1],
				anonymous,
				port,
				cells[4],
				position,
				turn,
				new Vector3(size, size, size),
				office,
				window,
				Origins(cells[16], line),
				cells[17]);
		}

		private static void ParseLine(LetterMissionDefinition spot, bool hideout, string text, int line)
		{
			string[] cells = text.Split(new[] { ',' }, 3);
			if (cells.Length != 3 || cells[2].Length == 0)
			{
				throw Bad(line, "it has no origins or text");
			}

			int[] origins = cells[1] == "*" ? null : Origins(cells[1], line);
			if (origins == null && spot.HasLines(hideout))
			{
				throw Bad(line, "a * row must be its spot's only " + cells[0] + " row");
			}

			foreach (int origin in origins ?? Array.Empty<int>())
			{
				if (Array.IndexOf(spot.SpawnPortIndices, origin) < 0)
				{
					throw Bad(line, "the origin " + origin + " is not among the spot's origins");
				}

				if (spot.Says(hideout, origin))
				{
					throw Bad(line, "the origin " + origin + " already has a " + cells[0] + " row");
				}
			}

			spot.AddLine(hideout, origins, cells[2]);
		}

		private static void Finish(LetterMissionDefinition spot, int line)
		{
			if (spot == null)
			{
				return;
			}

			foreach (int origin in spot.SpawnPortIndices)
			{
				if (!spot.Says(false, origin))
				{
					throw Bad(line, "the spot's origin " + origin + " has no line row");
				}
			}
		}

		private static int[] Origins(string cell, int line)
		{
			string[] parts = cell.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
			if (parts.Length == 0)
			{
				throw Bad(line, "it has no origins");
			}

			var origins = new int[parts.Length];
			for (int i = 0; i < parts.Length; i++)
			{
				if (!int.TryParse(parts[i], out origins[i]) ||
					origins[i] < 0 ||
					Array.IndexOf(origins, origins[i], 0, i) >= 0)
				{
					throw Bad(line, "the origin " + parts[i] + " is not a port number, or is written twice");
				}
			}

			return origins;
		}

		private static float Number(string cell, int line)
		{
			if (!float.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
			{
				throw Bad(line, "'" + cell + "' is not a number");
			}

			return value;
		}

		private static InvalidDataException Bad(int line, string why)
		{
			return new InvalidDataException("Postal Expansion: " + TableName + " line " + line + ": " + why + ".");
		}
	}

	internal readonly struct LetterMissionSaveKeys
	{
		internal LetterMissionSaveKeys(string activeMissions, string claimedOffers)
		{
			ActiveMissions = activeMissions;
			ClaimedOffers = claimedOffers;
		}

		internal string ActiveMissions { get; }
		internal string ClaimedOffers { get; }
	}

	internal sealed class LetterMissionSet
	{
		private readonly string categoryName;
		private readonly IReadOnlyList<LetterMissionDefinition> definitions;
		private readonly Dictionary<string, LetterMissionDefinition> definitionsById;
		private readonly LetterMissionSaveKeys saveKeys;
		private readonly int requiredReputation;
		private readonly float dueDayBaseSpeed;
		private readonly int fixedGoldReward;
		private readonly Func<Port, string> getMissionName;

		private ConditionalWeakTable<Mission, MissionData> missionData =
			new ConditionalWeakTable<Mission, MissionData>();
		private readonly Dictionary<string, Mission> dailyOffers =
			new Dictionary<string, Mission>(StringComparer.Ordinal);
		private readonly HashSet<string> claimedOffers =
			new HashSet<string>(StringComparer.Ordinal);
		private int dailyOfferDay = int.MinValue;

		internal LetterMissionSet(
			string categoryName,
			IReadOnlyList<LetterMissionDefinition> definitions,
			LetterMissionSaveKeys saveKeys,
			int requiredReputation,
			float dueDayBaseSpeed,
			int fixedGoldReward,
			Func<Port, string> getMissionName)
		{
			this.categoryName = categoryName;
			this.definitions = definitions;
			this.saveKeys = saveKeys;
			this.requiredReputation = requiredReputation;
			this.dueDayBaseSpeed = dueDayBaseSpeed;
			this.fixedGoldReward = fixedGoldReward;
			this.getMissionName = getMissionName;

			definitionsById = new Dictionary<string, LetterMissionDefinition>(
				StringComparer.Ordinal);
			foreach (LetterMissionDefinition definition in definitions)
			{
				definitionsById.Add(definition.Id, definition);
			}
		}

		internal void AddMissions(Port origin, List<Mission> missions)
		{
			if (origin == null || missions == null)
			{
				return;
			}

			EnsureDailyOffers();
			foreach (LetterMissionDefinition definition in definitions)
			{
				if (!dailyOffers.TryGetValue(definition.Id, out Mission offer) ||
					offer == null ||
					offer.originPort != origin ||
					!CanOfferFrom(origin, offer.destinationPort) ||
					offer.missionIndex != -1 ||
					IsClaimed(definition.Id) ||
					HasActiveMission(definition.Id))
				{
					continue;
				}

				missions.Add(offer);
			}
		}

		internal List<string> GetDebugStatusLines()
		{
			EnsureDailyOffers();
			var lines = new List<string>();
			foreach (LetterMissionDefinition definition in definitions)
			{
				string status;
				if (TryGetActiveMission(definition.Id, out Mission activeMission))
				{
					status = "active from " + GetPortName(activeMission.originPort);
				}
				else if (IsClaimed(definition.Id))
				{
					status = "already claimed today";
				}
				else if (dailyOffers.TryGetValue(
						definition.Id,
						out Mission offer) &&
					offer != null &&
					offer.missionIndex == -1 &&
					CanOfferFrom(offer.originPort, offer.destinationPort))
				{
					status = GetPortName(offer.originPort);
				}
				else
				{
					status = "not available today";
				}

				lines.Add(
					categoryName + " | " +
					definition.LocationDescription + ": " + status);
			}

			return lines;
		}

		internal bool TryGetDefinition(
			Mission mission,
			out LetterMissionDefinition definition)
		{
			if (mission != null &&
				missionData.TryGetValue(mission, out MissionData data))
			{
				definition = data.Definition;
				return true;
			}

			definition = null;
			return false;
		}

		internal void MissionAccepted(Mission mission)
		{
			if (!TryGetDefinition(mission, out LetterMissionDefinition definition) ||
				mission.missionIndex < 0 ||
				PlayerMissions.missions == null ||
				mission.missionIndex >= PlayerMissions.missions.Length ||
				PlayerMissions.missions[mission.missionIndex] != mission)
			{
				return;
			}

			claimedOffers.Add(GetClaimKey(GameState.day, definition.Id));
		}

		internal void MissionDelivered(Mission mission)
		{
			if (TryGetDefinition(mission, out LetterMissionDefinition definition))
			{
				claimedOffers.Add(GetClaimKey(GameState.day, definition.Id));
			}
		}

		internal void SavePersistentState()
		{
			if (GameState.modData == null)
			{
				GameState.modData = new Dictionary<string, string>();
			}

			var activeEntries = new List<string>();
			if (PlayerMissions.missions != null)
			{
				for (int i = 0; i < PlayerMissions.missions.Length; i++)
				{
					Mission mission = PlayerMissions.missions[i];
					if (!TryGetDefinition(mission, out LetterMissionDefinition definition) ||
						mission.originPort == null ||
						mission.destinationPort == null)
					{
						continue;
					}

					activeEntries.Add(string.Join(",",
						i,
						mission.originPort.portIndex,
						mission.destinationPort.portIndex,
						definition.Id));
				}
			}

			GameState.modData[saveKeys.ActiveMissions] =
				string.Join(";", activeEntries);
			PruneClaimsForCurrentDay();
			var claims = new List<string>(claimedOffers);
			claims.Sort(StringComparer.Ordinal);
			GameState.modData[saveKeys.ClaimedOffers] = string.Join(";", claims);
		}

		internal void LoadPersistentState(
			params LetterMissionSaveKeys[] legacySaveKeys)
		{
			ResetRuntimeState();
			if (GameState.modData == null)
			{
				return;
			}

			LoadClaims(saveKeys);
			LoadActiveMissions(saveKeys);
			foreach (LetterMissionSaveKeys legacyKeys in legacySaveKeys)
			{
				LoadClaims(legacyKeys);
				LoadActiveMissions(legacyKeys);
			}
		}

		internal void ResetRuntimeState()
		{
			missionData = new ConditionalWeakTable<Mission, MissionData>();
			dailyOffers.Clear();
			claimedOffers.Clear();
			dailyOfferDay = int.MinValue;
		}

		private void LoadClaims(LetterMissionSaveKeys sourceKeys)
		{
			if (!GameState.modData.TryGetValue(
					sourceKeys.ClaimedOffers,
					out string claimData))
			{
				return;
			}

			string currentDayPrefix = GameState.day + ",";
			foreach (string claim in claimData.Split(
				new[] { ';' },
				StringSplitOptions.RemoveEmptyEntries))
			{
				if (!claim.StartsWith(currentDayPrefix, StringComparison.Ordinal))
				{
					continue;
				}

				string missionId = claim.Substring(currentDayPrefix.Length);
				if (definitionsById.ContainsKey(missionId))
				{
					claimedOffers.Add(claim);
				}
			}
		}

		private void LoadActiveMissions(LetterMissionSaveKeys sourceKeys)
		{
			if (PlayerMissions.missions == null ||
				!GameState.modData.TryGetValue(
					sourceKeys.ActiveMissions,
					out string activeData))
			{
				return;
			}

			foreach (string entry in activeData.Split(
				new[] { ';' },
				StringSplitOptions.RemoveEmptyEntries))
			{
				string[] fields = entry.Split(',');
				if (fields.Length != 4 ||
					!int.TryParse(fields[0], out int slot) ||
					!int.TryParse(fields[1], out int originIndex) ||
					!int.TryParse(fields[2], out int destinationIndex) ||
					slot < 0 ||
					slot >= PlayerMissions.missions.Length ||
					!definitionsById.TryGetValue(fields[3], out LetterMissionDefinition definition))
				{
					continue;
				}

				Mission mission = PlayerMissions.missions[slot];
				if (PostalMail.IsRegisteredLetter(PostalMail.SaveableOf(mission)) &&
					mission.missionIndex == slot &&
					mission.originPort != null &&
					mission.destinationPort != null &&
					mission.originPort.portIndex == originIndex &&
					mission.destinationPort.portIndex == destinationIndex &&
					definition.DestinationPortIndex == destinationIndex)
				{
					Attach(mission, definition);
					claimedOffers.Add(
						GetClaimKey(GameState.day, definition.Id));
				}
			}
		}

		private void EnsureDailyOffers()
		{
			if (dailyOfferDay == GameState.day)
			{
				return;
			}

			if (Port.ports == null || Letter.Prefab == null || Sun.sun == null)
			{
				return;
			}

			dailyOffers.Clear();
			dailyOfferDay = GameState.day;
			PruneClaimsForCurrentDay();

			foreach (LetterMissionDefinition definition in definitions)
			{
				if (IsClaimed(definition.Id) || HasActiveMission(definition.Id))
				{
					continue;
				}

				Port destination = GetPort(definition.DestinationPortIndex);
				if (destination == null)
				{
					continue;
				}

				var eligibleOrigins = new List<Port>();
				foreach (int portIndex in definition.SpawnPortIndices)
				{
					Port origin = GetPort(portIndex);
					if (CanOfferFrom(origin, destination))
					{
						eligibleOrigins.Add(origin);
					}
				}

				if (eligibleOrigins.Count == 0)
				{
					continue;
				}

				ValidatePortName(definition, destination);
				var random = new Random(GetSelectionSeed(definition.Id));
				Port selectedOrigin =
					eligibleOrigins[random.Next(eligibleOrigins.Count)];
				dailyOffers[definition.Id] = CreateMission(
					selectedOrigin,
					destination,
					definition);
			}
		}

		private bool CanOfferFrom(Port origin, Port destination)
		{
			if (origin == null || destination == null ||
				PlayerReputation.GetRepLevel(origin.region) < requiredReputation)
			{
				return false;
			}

			float distance = Mission.GetDistance(origin, destination);
			return PostalMail.IsWithinVanillaReputationRange(origin, distance);
		}

		private Mission CreateMission(
			Port origin,
			Port destination,
			LetterMissionDefinition definition)
		{
			Good letterGood = Letter.Prefab.GetComponent<Good>();
			float missionDistance = LetterMissionRoute.GetMissionDistance(
				origin,
				destination,
				definition);
			int dueDay = definition.UseDeliveryLocationForRoute
				? MailDueDateCalculator.CalculateFromMissionDistance(
					origin,
					missionDistance,
					letterGood,
					dueDayBaseSpeed)
				: MailDueDateCalculator.Calculate(
					origin,
					destination,
					letterGood,
					dueDayBaseSpeed);

			var mission = new Mission(
				origin,
				destination,
				Letter.Prefab,
				1,
				fixedGoldReward,
				1f,
				0,
				dueDay);
			mission.missionName = getMissionName(destination);
			if (definition.UseDeliveryLocationForRoute)
			{
				mission.distance = missionDistance;
			}
			mission.pricePerKm = 0f;
			Attach(mission, definition);
			return mission;
		}

		private void Attach(Mission mission, LetterMissionDefinition definition)
		{
			if (mission == null ||
				definition == null ||
				TryGetDefinition(mission, out _))
			{
				return;
			}

			missionData.Add(mission, new MissionData(definition));
			ApplyDeliveryRoute(mission, definition);
			mission.totalPrice = fixedGoldReward;
			mission.pricePerKm = 0f;
			mission.missionName = getMissionName(mission.destinationPort);
		}

		private void ApplyDeliveryRoute(Mission mission, LetterMissionDefinition definition)
		{
			if (!definition.UseDeliveryLocationForRoute)
			{
				return;
			}

			float portDistance = Mission.GetDistance(
				mission.originPort,
				mission.destinationPort);
			float routeDistance = LetterMissionRoute.GetMissionDistance(
				mission.originPort,
				mission.destinationPort,
				definition);
			float oldRouteDifference = Mathf.Abs(mission.distance - portDistance);
			float newRouteDifference = Mathf.Abs(mission.distance - routeDistance);
			if (oldRouteDifference < newRouteDifference)
			{
				Good letterGood = mission.goodPrefab.GetComponent<Good>();
				int oldDueDay = MailDueDateCalculator.CalculateFromMissionDistance(
					mission.originPort,
					portDistance,
					letterGood,
					dueDayBaseSpeed);
				int newDueDay = MailDueDateCalculator.CalculateFromMissionDistance(
					mission.originPort,
					routeDistance,
					letterGood,
					dueDayBaseSpeed);
				mission.dueDay += newDueDay - oldDueDay;
			}

			mission.distance = routeDistance;
		}

		private bool HasActiveMission(string missionId)
		{
			return TryGetActiveMission(missionId, out _);
		}

		private bool TryGetActiveMission(
			string missionId,
			out Mission activeMission)
		{
			activeMission = null;
			if (PlayerMissions.missions == null)
			{
				return false;
			}

			foreach (Mission mission in PlayerMissions.missions)
			{
				if (TryGetDefinition(mission, out LetterMissionDefinition definition) &&
					string.Equals(definition.Id, missionId, StringComparison.Ordinal))
				{
					activeMission = mission;
					return true;
				}
			}

			return false;
		}

		private static string GetPortName(Port port)
		{
			return port != null ? port.GetPortName() : "unknown port";
		}

		private static Port GetPort(int portIndex)
		{
			return Port.ports != null &&
				portIndex >= 0 &&
				portIndex < Port.ports.Length
					? Port.ports[portIndex]
					: null;
		}

		private void ValidatePortName(LetterMissionDefinition definition, Port destination)
		{
			if (!string.Equals(
					definition.DestinationPortName,
					destination.GetPortName(),
					StringComparison.Ordinal))
			{
				Debug.LogWarning(
					"Postal Expansion: " + categoryName + " mission " +
					definition.Id + " expects port " +
					definition.DestinationPortName + " but index " +
					definition.DestinationPortIndex + " is " +
					destination.GetPortName() + ".");
			}
		}

		private static int GetSelectionSeed(string missionId)
		{
			unchecked
			{
				int hash = 17;
				foreach (char character in missionId)
				{
					hash = hash * 31 + character;
				}

				return (GameState.day + 761) * 31 + hash;
			}
		}

		private bool IsClaimed(string missionId)
		{
			return claimedOffers.Contains(GetClaimKey(GameState.day, missionId));
		}

		private static string GetClaimKey(int day, string missionId)
		{
			return day + "," + missionId;
		}

		private void PruneClaimsForCurrentDay()
		{
			string currentDayPrefix = GameState.day + ",";
			claimedOffers.RemoveWhere(
				claim => !claim.StartsWith(
					currentDayPrefix,
					StringComparison.Ordinal));
		}

		private sealed class MissionData
		{
			internal MissionData(LetterMissionDefinition definition)
			{
				Definition = definition;
			}

			internal LetterMissionDefinition Definition { get; }
		}
	}

	internal static class LetterMissionRoute
	{
		internal static float GetMissionDistance(
			Port origin,
			Port destination,
			LetterMissionDefinition definition)
		{
			float portDistance = Mission.GetDistance(origin, destination);
			if (!definition.UseDeliveryLocationForRoute ||
				destination == null ||
				destination.portIndex != definition.DestinationPortIndex)
			{
				return portDistance;
			}

			return portDistance + definition.DistanceToOffice / 100f;
		}
	}

	internal readonly struct LetterDeliveryWindow
	{
		internal LetterDeliveryWindow(
			float startHour,
			float endHour,
			string displayHours)
		{
			StartHour = startHour;
			EndHour = endHour;
			DisplayHours = displayHours;
		}

		internal float StartHour { get; }
		internal float EndHour { get; }
		internal string DisplayHours { get; }
	}

	internal static class LetterDeliveryHours
	{
		internal static bool IsOpen(LetterDeliveryWindow window)
		{
			if (Sun.sun == null)
			{
				return false;
			}

			float localTime = Sun.sun.localTime;
			return window.StartHour <= window.EndHour
				? localTime >= window.StartHour && localTime <= window.EndHour
				: localTime >= window.StartHour || localTime <= window.EndHour;
		}

		internal static string GetDisplayHours(LetterDeliveryWindow window)
		{
			return window.DisplayHours;
		}
	}

	internal sealed class LetterDeliveryArea : MonoBehaviour
	{
		private Port port;
		private LetterMissionDefinition definition;
		private LetterDialoguePresenceArea dialogueArea;
		private Good waitingLetter;
		private bool closedNoticeShown;

		internal void Initialize(
			Port destinationPort,
			LetterMissionDefinition missionDefinition,
			LetterDialoguePresenceArea presenceArea)
		{
			port = destinationPort;
			definition = missionDefinition;
			dialogueArea = presenceArea;
		}

		private void OnTriggerEnter(Collider other)
		{
			Good letter = other.GetComponentInParent<Good>();
			if (!IsLetter(letter))
			{
				return;
			}

			if (!TryGetMatchingMission(letter, out _))
			{
				ShowNotification("Wrong Letter!");
				return;
			}

			waitingLetter = letter;
			closedNoticeShown = false;
			TryDeliver();
		}

		private void OnTriggerExit(Collider other)
		{
			Good letter = other.GetComponentInParent<Good>();
			if (letter == waitingLetter)
			{
				waitingLetter = null;
				closedNoticeShown = false;
			}
		}

		private void Update()
		{
			if (waitingLetter != null &&
				LetterDeliveryHours.IsOpen(definition.DeliveryWindow))
			{
				TryDeliver();
			}
		}

		private void TryDeliver()
		{
			if (waitingLetter == null ||
				!TryGetMatchingMission(waitingLetter, out Mission mission))
			{
				waitingLetter = null;
				return;
			}

			if (!LetterDeliveryHours.IsOpen(definition.DeliveryWindow))
			{
				if (!closedNoticeShown)
				{
					closedNoticeShown = true;
					ShowNotification("Wrong Time!");
				}

				return;
			}

			Good deliveredLetter = waitingLetter;
			waitingLetter = null;
			closedNoticeShown = false;
			string dialogueText = definition.GetDeliveryDialogue(mission);
			LetterMissions.MissionDelivered(mission);
			deliveredLetter.Deliver();
			dialogueArea?.ShowForDelivery(dialogueText);
		}

		private bool TryGetMatchingMission(Good letter, out Mission mission)
		{
			mission = null;
			if (letter == null || PlayerMissions.missions == null)
			{
				return false;
			}

			int missionIndex = letter.GetMissionIndex();
			if (missionIndex < 0 || missionIndex >= PlayerMissions.missions.Length)
			{
				return false;
			}

			mission = PlayerMissions.missions[missionIndex];
			return mission != null &&
				mission.missionIndex == missionIndex &&
				mission.destinationPort == port &&
				LetterMissions.TryGetDefinition(
					mission,
					out LetterMissionDefinition assignedDefinition) &&
				string.Equals(
					assignedDefinition.Id,
					definition.Id,
					StringComparison.Ordinal);
		}

		private static bool IsLetter(Good good)
		{
			SaveablePrefab saveable =
				good != null ? good.GetComponent<SaveablePrefab>() : null;
			return PostalMail.IsRegisteredLetter(saveable);
		}

		private static void ShowNotification(string message)
		{
			if (NotificationUi.instance != null)
			{
				NotificationUi.instance.ShowNotification(message);
			}
		}
	}

	[HarmonyPatch(typeof(PortDude), "Awake")]
	internal static class LetterDeliveryAreaCreationPatch
	{
		private const string AreaRootPrefix =
			"postal_expansion_letter_";

		private static void Postfix(PortDude __instance)
		{
			if (__instance == null || __instance.GetPort() == null)
			{
				return;
			}

			foreach (LetterMissionDefinition definition in
				LetterMissionDefinitions.All)
			{
				if (definition.DestinationPortIndex ==
					__instance.GetPort().portIndex)
				{
					EnsureArea(__instance, definition);
				}
			}
		}

		private static void EnsureArea(
			PortDude portDude,
			LetterMissionDefinition definition)
		{
			string rootName = AreaRootPrefix + definition.Id;
			Transform parent = GetAreaParent(portDude, definition);
			if (parent == null || parent.Find(rootName) != null)
			{
				return;
			}

			var root = new GameObject(rootName);
			if (definition.HangsUnderPort)
			{
				root.transform.position =
					portDude.transform.TransformPoint(definition.LocalPosition);
				root.transform.rotation =
					portDude.transform.rotation *
					Quaternion.Euler(definition.LocalEulerAngles);
				root.transform.SetParent(parent, true);
			}
			else
			{
				root.transform.SetParent(parent, false);
				root.transform.localPosition = definition.LocalPosition;
				root.transform.localRotation =
					Quaternion.Euler(definition.LocalEulerAngles);
			}

			LetterDialoguePresenceArea dialogueArea =
				CreateDialogueArea(root, definition);
			CreateDeliveryArea(
				root,
				portDude.GetPort(),
				definition,
				dialogueArea);
		}

		// A spot away from its clerk hangs under the port object, the clerk's sibling on the same island: the island carries it as the
		// game moves the island, and the island's far-object switch (IslandPerformanceSwitcher) never hides the port object.
		private static Transform GetAreaParent(
			PortDude portDude,
			LetterMissionDefinition definition)
		{
			return definition.HangsUnderPort
				? portDude.GetPort().transform
				: portDude.transform;
		}

		internal static bool TryGetAreaTransform(
			LetterMissionDefinition definition,
			out Transform areaTransform)
		{
			areaTransform = null;
			if (definition == null)
			{
				return false;
			}

			Transform parent = null;
			if (Port.ports != null &&
				definition.DestinationPortIndex >= 0 &&
				definition.DestinationPortIndex < Port.ports.Length)
			{
				Port destination = Port.ports[definition.DestinationPortIndex];
				if (definition.HangsUnderPort)
				{
					parent = destination != null ? destination.transform : null;
				}
				else
				{
					PortDude portDude = destination != null
						? destination.GetDude()
						: null;
					parent = portDude != null ? portDude.transform : null;
				}
			}

			areaTransform = parent != null
				? parent.Find(AreaRootPrefix + definition.Id)
				: null;
			return areaTransform != null;
		}

		private static LetterDialoguePresenceArea CreateDialogueArea(
			GameObject root,
			LetterMissionDefinition definition)
		{
			var areaObject = new GameObject(
				"postal_expansion_letter_dialogue_" + definition.Id);
			areaObject.layer = 2;
			areaObject.transform.SetParent(root.transform, false);

			BoxCollider collider = areaObject.AddComponent<BoxCollider>();
			collider.isTrigger = true;
			collider.size = definition.TriggerSize * 5f;
			AddTriggerRigidbody(areaObject);

			LetterDialoguePresenceArea area =
				areaObject.AddComponent<LetterDialoguePresenceArea>();
			area.Initialize(definition);
			return area;
		}

		private static void CreateDeliveryArea(
			GameObject root,
			Port port,
			LetterMissionDefinition definition,
			LetterDialoguePresenceArea dialogueArea)
		{
			var areaObject = new GameObject(
				"postal_expansion_letter_delivery_" + definition.Id);
			areaObject.layer = 2;
			areaObject.transform.SetParent(root.transform, false);

			BoxCollider collider = areaObject.AddComponent<BoxCollider>();
			collider.isTrigger = true;
			collider.size = definition.TriggerSize;
			AddTriggerRigidbody(areaObject);

			LetterDeliveryArea area = areaObject.AddComponent<LetterDeliveryArea>();
			area.Initialize(port, definition, dialogueArea);
		}

		private static void AddTriggerRigidbody(GameObject areaObject)
		{
			Rigidbody body = areaObject.AddComponent<Rigidbody>();
			body.isKinematic = true;
			body.useGravity = false;
		}
	}

	internal sealed class LetterDeliveryDialogue
	{
		private const string BubbleGraphicsName = "gfx";
		private const string BubbleReferenceText =
			"Share a drink with a fellow sailor?";
		private const int DialogueWrapCharacterLimit = 40;
		private const float ObserverOffset = 0.75f;
		private const float HeadHeightOffset = 0.5f;
		private const float MinimumBubbleWidthMultiplier = 0.35f;
		private const float MaximumBubbleWidthMultiplier = 1.8f;

		private static bool missingBubbleGraphicsWarningLogged;

		private readonly Transform anchor;
		private readonly int portIndex;
		private bool missingTemplateWarningLogged;
		private GameObject panel;
		private TextMesh text;
		private Transform bubbleGraphics;
		private Vector3 baseBubbleScale;
		private float baseTextWidth;

		internal LetterDeliveryDialogue(Transform dialogueAnchor, int destinationPortIndex)
		{
			anchor = dialogueAnchor;
			portIndex = destinationPortIndex;
		}

		internal bool Show(string dialogueText)
		{
			if (!EnsureCreated())
			{
				return false;
			}

			string wrappedText = Wrap(
				dialogueText,
				DialogueWrapCharacterLimit);
			text.text = wrappedText;
			ResizeBubble(wrappedText);
			PositionTowardObserver();
			panel.SetActive(true);
			FaceObserver();
			return true;
		}

		internal void Hide()
		{
			if (panel != null)
			{
				panel.SetActive(false);
			}
		}

		internal void FaceObserver()
		{
			if (panel == null ||
				!panel.activeInHierarchy ||
				Refs.observerMirror == null)
			{
				return;
			}

			PositionTowardObserver();
			panel.transform.rotation = Refs.observerMirror.transform.rotation;
		}

		private void PositionTowardObserver()
		{
			if (panel == null || Refs.observerMirror == null)
			{
				return;
			}

			Vector3 towardObserver =
				Refs.observerMirror.transform.position - anchor.position;
			towardObserver.y = 0f;

			if (towardObserver.sqrMagnitude < 0.001f)
			{
				towardObserver = -anchor.forward;
			}
			else
			{
				towardObserver.Normalize();
			}

			Vector3 panelPosition =
				anchor.position + towardObserver * ObserverOffset;
			panelPosition.y =
				Refs.observerMirror.transform.position.y + HeadHeightOffset;
			panel.transform.position = panelPosition;
		}

		private bool EnsureCreated()
		{
			if (panel != null && text != null)
			{
				return true;
			}

			panel = LetterDialogueTemplate.Create(anchor, out text);
			if (panel == null || text == null)
			{
				if (!missingTemplateWarningLogged)
				{
					missingTemplateWarningLogged = true;
					Debug.LogWarning(
						"Postal Expansion: the letter dialogue template is unavailable at port " +
						portIndex + ".");
				}

				return false;
			}

			InitializeBubbleLayout();
			panel.SetActive(false);
			return true;
		}

		private void InitializeBubbleLayout()
		{
			Transform bubbleRoot = text != null ? text.transform.parent : null;
			bubbleGraphics = bubbleRoot != null
				? bubbleRoot.Find(BubbleGraphicsName)
				: null;

			if (bubbleGraphics == null || text == null || text.font == null)
			{
				if (!missingBubbleGraphicsWarningLogged)
				{
					missingBubbleGraphicsWarningLogged = true;
					Debug.LogWarning(
						"Postal Expansion: letter dialogue bubble graphics could not be found; dynamic sizing is disabled.");
				}

				return;
			}

			baseBubbleScale = bubbleGraphics.localScale;
			baseTextWidth = MeasureMaximumLineWidth(BubbleReferenceText);
		}

		private void ResizeBubble(string dialogueText)
		{
			if (bubbleGraphics == null ||
				text == null ||
				text.font == null ||
				baseTextWidth <= 0f)
			{
				return;
			}

			bubbleGraphics.localScale = baseBubbleScale;
			float renderedTextWidth = MeasureMaximumLineWidth(dialogueText);
			if (renderedTextWidth <= 0f)
			{
				return;
			}

			float widthMultiplier = Mathf.Clamp(
				renderedTextWidth / baseTextWidth,
				MinimumBubbleWidthMultiplier,
				MaximumBubbleWidthMultiplier);
			Vector3 scale = baseBubbleScale;
			scale.x *= widthMultiplier;
			bubbleGraphics.localScale = scale;
		}

		private float MeasureMaximumLineWidth(string value)
		{
			text.font.RequestCharactersInTexture(
				value,
				text.fontSize,
				text.fontStyle);

			float lineWidth = 0f;
			float maximumLineWidth = 0f;
			foreach (char character in value)
			{
				if (character == '\n')
				{
					maximumLineWidth = Mathf.Max(
						maximumLineWidth,
						lineWidth);
					lineWidth = 0f;
					continue;
				}

				if (text.font.GetCharacterInfo(
						character,
						out CharacterInfo info,
						text.fontSize,
						text.fontStyle))
				{
					lineWidth += info.advance;
				}
			}

			return Mathf.Max(maximumLineWidth, lineWidth);
		}

		private static string Wrap(string value, int size)
		{
			value = value.TrimStart(Array.Empty<char>());
			if (value.Length <= size)
			{
				return value;
			}

			int breakIndex = value.LastIndexOf(' ', size);
			if (breakIndex == -1)
			{
				breakIndex = Mathf.Min(value.Length, size);
			}

			return value.Substring(0, breakIndex) +
				(breakIndex >= value.Length
					? string.Empty
					: "\n" + Wrap(value.Substring(breakIndex), size));
		}
	}

	internal sealed class LetterDialoguePresenceArea : MonoBehaviour
	{
		private const float DialogueRetryInterval = 0.5f;

		private readonly HashSet<Collider> playerColliders =
			new HashSet<Collider>();

		private LetterDeliveryDialogue dialogue;
		private string pendingText;
		private bool shown;
		private bool consumed;
		private float nextDialogueRetryTime;

		internal void Initialize(
			LetterMissionDefinition missionDefinition)
		{
			dialogue = new LetterDeliveryDialogue(
				transform,
				missionDefinition.DestinationPortIndex);
		}

		internal void ShowForDelivery(string text)
		{
			if (string.IsNullOrEmpty(text) ||
				shown ||
				pendingText != null)
			{
				return;
			}

			consumed = false;
			pendingText = text;
			nextDialogueRetryTime = 0f;
			TryShow();
		}

		private void OnTriggerEnter(Collider other)
		{
			if (other.CompareTag("Player"))
			{
				playerColliders.Add(other);
				TryShow();
			}
		}

		private void OnTriggerExit(Collider other)
		{
			if (!other.CompareTag("Player"))
			{
				return;
			}

			playerColliders.Remove(other);
			if (playerColliders.Count != 0)
			{
				return;
			}

			if (shown)
			{
				dialogue.Hide();
			}

			shown = false;
			consumed = true;
			pendingText = null;
			nextDialogueRetryTime = 0f;
		}

		private void Update()
		{
			if (shown)
			{
				dialogue.FaceObserver();
				return;
			}

			if (pendingText != null &&
				playerColliders.Count > 0 &&
				Time.time >= nextDialogueRetryTime)
			{
				nextDialogueRetryTime = Time.time + DialogueRetryInterval;
				TryShow();
			}
		}

		private void TryShow()
		{
			if (shown || consumed || pendingText == null || playerColliders.Count == 0)
			{
				return;
			}

			shown = dialogue.Show(pendingText);
		}
	}

	internal static class LetterDialogueTemplate
	{
		private const string TemplateObjectName =
			"postal_expansion_letter_dialogue_template";

		private static GameObject template;
		private static string textRelativePath;

		internal static bool TryCapture(TavernRumorsDude source)
		{
			if (template != null)
			{
				return true;
			}

			if (source == null ||
				source.speechUI == null ||
				source.text == null)
			{
				return false;
			}

			string sourceTextPath = GetRelativePath(
				source.speechUI.transform,
				source.text.transform);
			if (sourceTextPath == null)
			{
				return false;
			}

			GameObject captured = Object.Instantiate(source.speechUI);
			captured.name = TemplateObjectName;
			captured.transform.SetParent(null, true);

			if (source.drinkButton != null)
			{
				string buttonPath = GetRelativePath(
					source.speechUI.transform,
					source.drinkButton.transform);
				Transform button = FindRelativeTransform(
					captured.transform,
					buttonPath);
				if (button != null)
				{
					button.gameObject.SetActive(false);
					Object.Destroy(button.gameObject);
				}
			}

			captured.SetActive(false);
			Object.DontDestroyOnLoad(captured);
			template = captured;
			textRelativePath = sourceTextPath;
			return true;
		}

		internal static GameObject Create(
			Transform parent,
			out TextMesh dialogueText)
		{
			dialogueText = null;
			if (parent == null || (!EnsureCaptured() && template == null))
			{
				return null;
			}

			GameObject panel = Object.Instantiate(template);
			panel.name = "postal_expansion_letter_dialogue";
			panel.transform.SetParent(parent, false);
			panel.transform.localPosition = Vector3.zero;
			panel.transform.localRotation = Quaternion.identity;

			Transform textTransform = FindRelativeTransform(
				panel.transform,
				textRelativePath);
			dialogueText = textTransform != null
				? textTransform.GetComponent<TextMesh>()
				: null;
			panel.SetActive(false);
			if (dialogueText != null)
			{
				return panel;
			}

			Object.Destroy(panel);
			return null;
		}

		internal static void Dispose()
		{
			if (template != null)
			{
				Object.Destroy(template);
			}

			template = null;
			textRelativePath = null;
		}

		private static bool EnsureCaptured()
		{
			if (template != null)
			{
				return true;
			}

			foreach (TavernRumorsDude source in
				Object.FindObjectsOfType<TavernRumorsDude>())
			{
				if (TryCapture(source))
				{
					return true;
				}
			}

			foreach (TavernRumorsDude source in
				Resources.FindObjectsOfTypeAll<TavernRumorsDude>())
			{
				if (TryCapture(source))
				{
					return true;
				}
			}

			return false;
		}

		private static Transform FindRelativeTransform(
			Transform root,
			string relativePath)
		{
			if (root == null || relativePath == null)
			{
				return null;
			}

			return relativePath.Length == 0
				? root
				: root.Find(relativePath);
		}

		private static string GetRelativePath(Transform root, Transform child)
		{
			if (root == null || child == null)
			{
				return null;
			}

			var names = new List<string>();
			Transform current = child;
			while (current != null && current != root)
			{
				names.Add(current.name);
				current = current.parent;
			}

			if (current != root)
			{
				return null;
			}

			names.Reverse();
			return string.Join("/", names.ToArray());
		}
	}

	[HarmonyPatch(typeof(TavernRumorsDude), "Awake")]
	internal static class LetterDialogueTemplateCapturePatch
	{
		private static void Postfix(TavernRumorsDude __instance)
		{
			LetterDialogueTemplate.TryCapture(__instance);
		}
	}

	[HarmonyPatch(typeof(MissionDetailsUI), "InsertMissionData")]
	internal static class LetterMissionDetailsPatch
	{
		private const float LocationLabelPosition = 0.45f;
		private const float LocationValuePosition = 0.80f;
		private const float DeliveryHoursValueOffset = 0.50f;

		private const string LocationLabelObjectName =
			"postal_expansion_letter_location_label";
		private const string LocationValueObjectName =
			"postal_expansion_letter_location_value";
		private const string DeliveryHoursLabelObjectName =
			"postal_expansion_letter_delivery_hours_label";
		private const string DeliveryHoursValueObjectName =
			"postal_expansion_letter_delivery_hours_value";

		private static readonly FieldInfo LocationTextField =
			AccessTools.Field(typeof(MissionDetailsUI), "locationText");
		private static readonly FieldInfo DestinationTextField =
			AccessTools.Field(typeof(MissionDetailsUI), "destination");
		private static readonly FieldInfo DueTextField =
			AccessTools.Field(typeof(MissionDetailsUI), "due");
		private static readonly FieldInfo DistanceTextField =
			AccessTools.Field(typeof(MissionDetailsUI), "distance");
		private static readonly FieldInfo TotalGoldTextField =
			AccessTools.Field(typeof(MissionDetailsUI), "totalGold");
		private static readonly FieldInfo MapRendererField =
			AccessTools.Field(typeof(MissionDetailsUI), "mapRenderer");

		private static void Postfix(MissionDetailsUI __instance, Mission mission)
		{
			if (__instance == null ||
				LocationTextField == null ||
				DestinationTextField == null ||
				DueTextField == null ||
				DistanceTextField == null ||
				TotalGoldTextField == null)
			{
				return;
			}

			var destinationValue = DestinationTextField.GetValue(__instance) as TextMesh;
			var dueValue = DueTextField.GetValue(__instance) as TextMesh;
			var distanceText = DistanceTextField.GetValue(__instance) as TextMesh;
			var totalGoldText = TotalGoldTextField.GetValue(__instance) as TextMesh;
			if (destinationValue == null ||
				dueValue == null ||
				distanceText == null ||
				totalGoldText == null)
			{
				return;
			}

			Transform textRoot = destinationValue.transform.parent;
			Transform deliveryTextRoot = distanceText.transform.parent;
			TextMesh locationLabel = FindText(textRoot, LocationLabelObjectName);
			TextMesh locationValue = FindText(textRoot, LocationValueObjectName);
			TextMesh deliveryHoursLabel = FindText(
				deliveryTextRoot,
				DeliveryHoursLabelObjectName);
			TextMesh deliveryHoursValue = FindText(
				deliveryTextRoot,
				DeliveryHoursValueObjectName);
			TextMesh destinationLabel = FindTextByContent(
				textRoot,
				"Destination:");
			TextMesh cargoLabel = FindTextStartingWith(textRoot, "Cargo:");
			if (!LetterMissions.TryGetDefinition(
					mission,
					out LetterMissionDefinition definition))
			{
				SetActive(destinationLabel, true);
				SetActive(destinationValue, true);
				SetActive(locationLabel, false);
				SetActive(locationValue, false);
				SetActive(deliveryHoursLabel, false);
				SetActive(deliveryHoursValue, false);
				return;
			}

			totalGoldText.text =
				LetterMissions.GetFixedGoldReward(mission) + " " +
				PlayerGold.GetCurrencyName((int)Currency.gold);

			if (destinationLabel == null || cargoLabel == null)
			{
				Debug.LogWarning(
					"Postal Expansion: mission detail labels were not found.");
				return;
			}

			locationLabel = locationLabel ?? CloneText(
				destinationLabel,
				LocationLabelObjectName);
			locationValue = locationValue ?? CloneText(
				destinationValue,
				LocationValueObjectName);
			if (locationLabel == null || locationValue == null)
			{
				return;
			}

			if (definition.HideDestination)
			{
				locationLabel.transform.localPosition =
					destinationLabel.transform.localPosition;
				locationValue.transform.localPosition =
					destinationValue.transform.localPosition;
			}
			else
			{
				float destinationY = destinationValue.transform.localPosition.y;
				float cargoY = cargoLabel.transform.localPosition.y;
				SetLocalY(
					locationLabel.transform,
					Mathf.Lerp(destinationY, cargoY, LocationLabelPosition));
				SetLocalY(
					locationValue.transform,
					Mathf.Lerp(destinationY, cargoY, LocationValuePosition));
			}
			locationLabel.text = "Location:";
			locationValue.text = definition.LocationDescription;
			SetActive(destinationLabel, !definition.HideDestination);
			SetActive(destinationValue, !definition.HideDestination);
			SetActive(locationLabel, true);
			SetActive(locationValue, true);

			deliveryHoursLabel = deliveryHoursLabel ?? CloneText(
				distanceText,
				DeliveryHoursLabelObjectName);
			deliveryHoursValue = deliveryHoursValue ?? CloneText(
				dueValue,
				DeliveryHoursValueObjectName);
			if (deliveryHoursLabel != null && deliveryHoursValue != null)
			{
				float deliveryHoursY = Mathf.Lerp(
					dueValue.transform.localPosition.y,
					distanceText.transform.localPosition.y,
					0.5f);
				SetLocalY(deliveryHoursLabel.transform, deliveryHoursY);
				SetLocalY(deliveryHoursValue.transform, deliveryHoursY);
				deliveryHoursLabel.text = "Delivery hours:";
				deliveryHoursValue.text =
					LetterDeliveryHours.GetDisplayHours(definition.DeliveryWindow);
				SetActive(deliveryHoursLabel, true);
				SetActive(deliveryHoursValue, true);
				PositionDeliveryHoursValue(
					deliveryHoursLabel,
					deliveryHoursValue);
			}

			var mapLocationText = LocationTextField.GetValue(__instance) as TextMesh;
			var mapRenderer = MapRendererField?.GetValue(__instance) as Renderer;
			if (definition.ShowDeliveryCoordinates)
			{
				if (mapRenderer != null)
				{
					mapRenderer.gameObject.SetActive(false);
				}

				if (mapLocationText != null)
				{
					mapLocationText.text =
						FloatingOriginManager.instance != null &&
						LetterDeliveryAreaCreationPatch.TryGetAreaTransform(
							definition,
							out Transform deliveryArea)
							? GetVanillaLocationText(deliveryArea)
							: "approximate location:\nunavailable";
				}
			}
			else
			{
				if (mapLocationText != null)
				{
					mapLocationText.text = string.Empty;
				}
			}
		}

		private static string GetVanillaLocationText(Transform deliveryArea)
		{
			Vector3 globeCoordinates =
				FloatingOriginManager.instance.GetGlobeCoords(deliveryArea);
			int longitude = Mathf.RoundToInt(globeCoordinates.x);
			int latitude = Mathf.RoundToInt(globeCoordinates.z);
			string eastWest = longitude < 0 ? "W" : "E";
			string northSouth = latitude < 0 ? "S" : "N";

			return "approximate location:\n" +
				latitude + " " + northSouth + ", " +
				longitude + " " + eastWest;
		}

		private static TextMesh CloneText(TextMesh source, string objectName)
		{
			if (source == null || source.transform.parent == null)
			{
				return null;
			}

			GameObject clone = Object.Instantiate(
				source.gameObject,
				source.transform.parent);
			clone.name = objectName;
			return clone.GetComponent<TextMesh>();
		}

		internal static TextMesh FindText(Transform root, string objectName)
		{
			Transform child = root != null ? root.Find(objectName) : null;
			return child != null ? child.GetComponent<TextMesh>() : null;
		}

		internal static TextMesh FindTextByContent(Transform root, string content)
		{
			return FindText(root, text => string.Equals(
				text.Trim(),
				content,
				StringComparison.Ordinal));
		}

		private static TextMesh FindTextStartingWith(Transform root, string content)
		{
			return FindText(root, text => text.TrimStart().StartsWith(
				content,
				StringComparison.Ordinal));
		}

		private static TextMesh FindText(
			Transform root,
			Func<string, bool> predicate)
		{
			if (root == null)
			{
				return null;
			}

			foreach (TextMesh candidate in root.GetComponentsInChildren<TextMesh>(true))
			{
				if (candidate != null && predicate(candidate.text ?? string.Empty))
				{
					return candidate;
				}
			}

			return null;
		}

		private static void SetLocalY(Transform target, float y)
		{
			Vector3 position = target.localPosition;
			position.y = y;
			target.localPosition = position;
		}

		private static void PositionDeliveryHoursValue(
			TextMesh label,
			TextMesh value)
		{
			Vector3 textDirection =
				label.transform.localRotation * Vector3.right;
			Vector3 valueLocalPosition =
				label.transform.localPosition +
				textDirection.normalized * DeliveryHoursValueOffset;
			valueLocalPosition.y = value.transform.localPosition.y;
			valueLocalPosition.z = value.transform.localPosition.z;
			value.transform.localPosition = valueLocalPosition;
		}

		private static void SetActive(TextMesh text, bool active)
		{
			if (text != null)
			{
				text.gameObject.SetActive(active);
			}
		}
	}

	[HarmonyPatch(typeof(Mission), nameof(Mission.DeliverGood))]
	internal static class LetterRewardCurrencyPatch
	{
		private static readonly FieldInfo DestinationPortField =
			AccessTools.Field(typeof(Mission), nameof(Mission.destinationPort));
		private static readonly FieldInfo PortRegionField =
			AccessTools.Field(typeof(Port), nameof(Port.region));
		private static readonly MethodInfo MissionLogAddMethod =
			AccessTools.Method(typeof(MissionLog), nameof(MissionLog.AddToLog));
		private static readonly MethodInfo ResolveCurrencyMethod =
			AccessTools.Method(
					typeof(LetterRewardCurrencyPatch),
				nameof(ResolveCurrency));

		private static IEnumerable<CodeInstruction> Transpiler(
			IEnumerable<CodeInstruction> instructions)
		{
			var code = new List<CodeInstruction>(instructions);
			var insertionIndexes = new List<int>();

			for (int i = 0; i < code.Count; i++)
			{
				if (!LoadsDestinationRegion(code, i))
				{
					continue;
				}

				int regionLoadIndex = i + 2;
				bool initializesRewardRegion =
					regionLoadIndex + 1 < code.Count &&
					code[regionLoadIndex + 1].opcode == OpCodes.Stloc_0;
				bool suppliesMissionLogCurrency =
					regionLoadIndex + 1 < code.Count &&
					code[regionLoadIndex + 1].Calls(MissionLogAddMethod);

				if (initializesRewardRegion || suppliesMissionLogCurrency)
				{
					insertionIndexes.Add(regionLoadIndex + 1);
				}
			}

			if (insertionIndexes.Count != 2)
			{
				throw new InvalidOperationException(
					"Could not locate Mission.DeliverGood's reward currency paths.");
			}

			for (int i = insertionIndexes.Count - 1; i >= 0; i--)
			{
				code.InsertRange(
					insertionIndexes[i],
					new[]
					{
						new CodeInstruction(OpCodes.Ldarg_0),
						new CodeInstruction(OpCodes.Call, ResolveCurrencyMethod)
					});
			}

			return code;
		}

		private static bool LoadsDestinationRegion(
			IReadOnlyList<CodeInstruction> code,
			int index)
		{
			return index + 2 < code.Count &&
				code[index].opcode == OpCodes.Ldarg_0 &&
				code[index + 1].LoadsField(DestinationPortField) &&
				code[index + 2].LoadsField(PortRegionField);
		}

		private static int ResolveCurrency(
			PortRegion destinationRegion,
			Mission mission)
		{
			return LetterMissions.TryGetDefinition(mission, out _)
				? (int)Currency.gold
				: (int)destinationRegion;
		}
	}

	internal static class LetterMissionDebug
	{
		private const int EntriesPerPage = 5;
		private static int page;

		internal static void ShowSpawnLocations()
		{
			var statusLines = new List<string>();
			statusLines.AddRange(RegisteredLetterMissions.GetDebugStatusLines());
			statusLines.AddRange(AnonymousLetterMissions.GetDebugStatusLines());

			int pageCount = Mathf.Max(
				1,
				Mathf.CeilToInt((float)statusLines.Count / EntriesPerPage));
			page = Mathf.Clamp(page, 0, pageCount - 1);
			int startIndex = page * EntriesPerPage;
			int entriesOnPage = Mathf.Min(
				EntriesPerPage,
				statusLines.Count - startIndex);

			var pageLines = new List<string>
			{
				"Letter mission spawns (" + (page + 1) + "/" + pageCount + "):"
			};
			for (int i = 0; i < entriesOnPage; i++)
			{
				pageLines.Add(statusLines[startIndex + i]);
			}

			Debug.Log(
				"Postal Expansion: letter mission spawns: | " +
				string.Join(" | ", statusLines));
			if (NotificationUi.instance != null)
			{
				NotificationUi.instance.ShowNotification(
					string.Join("\n", pageLines));
			}

			page = (page + 1) % pageCount;
		}

		internal static void Reset()
		{
			page = 0;
		}
	}

	internal static class VanillaQuestState
	{
		private const int HideoutQuestIndex = 0;
		private const int CompletedQuestState = -5;

		internal static bool IsHideoutQuestComplete()
		{
			Quests quests = Quests.instance;
			return quests != null &&
				quests.currentQuests != null &&
				quests.currentQuests.Length > HideoutQuestIndex &&
				quests.currentQuests[HideoutQuestIndex] == CompletedQuestState;
		}
	}

	internal static class Letter
	{
		internal const string DisplayName = "Registered Letter";

		private const int QuestLetterItemIndex = 330;
		private const string InheritedLabelObjectName = "label";
		private const string LetterSealTextureFile = "registered_letter_seal.png";
		private const string LetterSealObjectName = "postal_expansion_registered_letter_seal";
		private const float LetterSealSize = 0.11f;
		private const float LetterSealSurfaceOffset = 0.002f;

		private static GameObject letterPrefab;
		private static readonly PostalSealVisual LetterSeal = new PostalSealVisual(
			LetterSealObjectName,
			LetterSealTextureFile,
			"registered_letter_seal",
			LetterSealSize);

		internal static GameObject Prefab => letterPrefab;

		// The item template: a copy of the game's mail kept off its prefab list, so it saves as mail, with the quest letter's look.
		internal static bool EnsureTemplate()
		{
			if (letterPrefab != null)
			{
				return true;
			}

			GameObject regularMailPrefab = PostalPrefabRegistration.GetRegularMail();
			GameObject questLetterPrefab = GetQuestLetter();
			if (regularMailPrefab == null ||
				questLetterPrefab == null ||
				!HasRequiredComponents(regularMailPrefab, questLetterPrefab))
			{
				Debug.LogWarning("Postal Expansion: mail prefab 221 or quest letter prefab 330 was not found; no Registered Letters.");
				return false;
			}

			letterPrefab = PostalPrefabRegistration.CreateTemplate(
				regularMailPrefab,
				"postal_expansion_registered_letter");
			letterPrefab.SetActive(true);
			Configure(letterPrefab);
			return true;
		}

		private static GameObject GetQuestLetter()
		{
			GameObject[] directory = PrefabsDirectory.instance != null
				? PrefabsDirectory.instance.directory
				: null;
			return directory != null && directory.Length > QuestLetterItemIndex
				? directory[QuestLetterItemIndex]
				: null;
		}

		private static bool HasRequiredComponents(
			GameObject regularMailPrefab,
			GameObject questLetterPrefab)
		{
			return regularMailPrefab.GetComponent<SaveablePrefab>() != null &&
				regularMailPrefab.GetComponent<ShipItem>() != null &&
				regularMailPrefab.GetComponent<Good>() != null &&
				regularMailPrefab.GetComponent<MeshFilter>() != null &&
				regularMailPrefab.GetComponent<MeshRenderer>() != null &&
				regularMailPrefab.GetComponent<BoxCollider>() != null &&
				questLetterPrefab.GetComponent<ShipItem>() != null &&
				questLetterPrefab.GetComponent<MeshFilter>() != null &&
				questLetterPrefab.GetComponent<MeshRenderer>() != null &&
				questLetterPrefab.GetComponent<BoxCollider>() != null;
		}

		// Turns a copy of the game's mail into a Registered Letter: the template, or a mail item loaded from a save for a letter mission.
		internal static void Configure(GameObject prefab)
		{
			GameObject questLetterPrefab = GetQuestLetter();
			if (questLetterPrefab == null)
			{
				return;
			}

			ShipItem targetItem = prefab.GetComponent<ShipItem>();
			ShipItem sourceItem = questLetterPrefab.GetComponent<ShipItem>();
			targetItem.name = DisplayName;
			targetItem.mass = 1f;
			targetItem.big = sourceItem.big;
			targetItem.holdDistance = sourceItem.holdDistance;
			targetItem.holdHeight = sourceItem.holdHeight;
			targetItem.heldRotationOffset = sourceItem.heldRotationOffset;
			targetItem.inventoryScale = sourceItem.inventoryScale;
			targetItem.inventoryRotation = sourceItem.inventoryRotation;
			targetItem.inventoryRotationX = sourceItem.inventoryRotationX;

			prefab.GetComponent<Good>().requiredRepLevel =
				RegisteredLetterMissions.RequiredReputation;

			MeshFilter sourceFilter = questLetterPrefab.GetComponent<MeshFilter>();
			MeshRenderer sourceRenderer = questLetterPrefab.GetComponent<MeshRenderer>();
			BoxCollider sourceCollider = questLetterPrefab.GetComponent<BoxCollider>();
			prefab.GetComponent<MeshFilter>().sharedMesh = sourceFilter.sharedMesh;
			prefab.GetComponent<MeshRenderer>().sharedMaterials = sourceRenderer.sharedMaterials;

			BoxCollider targetCollider = prefab.GetComponent<BoxCollider>();
			targetCollider.center = sourceCollider.center;
			targetCollider.size = sourceCollider.size;

			// At once, so a distance group built right after leaves it out.
			Transform inheritedLabel = prefab.transform.Find(InheritedLabelObjectName);
			if (inheritedLabel != null)
			{
				Object.DestroyImmediate(inheritedLabel.gameObject);
			}

			Vector3 sealPosition = targetCollider.center;
			sealPosition.z += targetCollider.size.z / 2f + LetterSealSurfaceOffset;
			LetterSeal.Ensure(prefab, sealPosition, Quaternion.identity);
			if (prefab.GetComponent<RegisteredLetterItem>() == null)
			{
				prefab.AddComponent<RegisteredLetterItem>();
			}
		}
	}

	internal static class NandTweaksCompatibility
	{
		internal const string PluginGuid = "com.nandbrew.nandtweaks";

		private const string DecalPatchTypeName =
			"NANDTweaks.MissionGoodsPatches+TextureReplacer";
		private const string DecalPostfixMethodName = "Postfix";

		internal static void Apply(Harmony harmony)
		{
			// Only with NANDTweaks loaded: AccessTools.TypeByName logs a HarmonyX warning for a missing type.
			if (!BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(PluginGuid))
			{
				return;
			}

			Type decalPatchType = AccessTools.TypeByName(DecalPatchTypeName);
			if (decalPatchType == null)
			{
				return;
			}

			MethodInfo decalPostfix = AccessTools.Method(
				decalPatchType,
				DecalPostfixMethodName,
				new[] { typeof(Good) });
			MethodInfo exclusionPrefix = AccessTools.Method(
				typeof(NandTweaksCompatibility),
				nameof(AllowMissionGoodsDecal));

			if (decalPostfix == null || exclusionPrefix == null)
			{
				Debug.LogWarning(
					"Postal Expansion: NANDTweaks mission decal compatibility could not be applied.");
				return;
			}

			harmony.Patch(decalPostfix, prefix: new HarmonyMethod(exclusionPrefix));
		}

		private static bool AllowMissionGoodsDecal(Good __0)
		{
			SaveablePrefab saveable = __0 == null
				? null
				: __0.GetComponent<SaveablePrefab>();

			return !PostalMail.IsRegisteredLetter(saveable);
		}
	}

	internal static class RegisteredLetterMissions
	{
		internal const int RequiredReputation = 7;
		internal const float DueDayBaseSpeed = 3.0f;
		internal const float ReputationMultiplier = 8f;
		internal const int FixedGoldReward = 1;
		internal const int SeverelyLatePenalty = -5000;

		private static readonly LetterMissionSaveKeys SaveKeys =
			new LetterMissionSaveKeys(
				"PostalExpansion.RegisteredLetter.Active.v1",
				"PostalExpansion.RegisteredLetter.Claimed.v1");

		private static readonly LetterMissionSet
			Missions = new LetterMissionSet(
				"Registered Letter",
				LetterMissionDefinitions.Registered,
				SaveKeys,
				RequiredReputation,
				DueDayBaseSpeed,
				FixedGoldReward,
				destination =>
					"Registered Letter to " + destination.GetPortName());

		internal static void AddMissions(Port origin, List<Mission> missions)
		{
			Missions.AddMissions(origin, missions);
		}

		internal static List<string> GetDebugStatusLines()
		{
			return Missions.GetDebugStatusLines();
		}

		internal static bool TryGetDefinition(
			Mission mission,
			out LetterMissionDefinition definition)
		{
			return Missions.TryGetDefinition(mission, out definition);
		}

		internal static void MissionAccepted(Mission mission)
		{
			Missions.MissionAccepted(mission);
		}

		internal static void MissionDelivered(Mission mission)
		{
			Missions.MissionDelivered(mission);
		}

		internal static void SavePersistentState()
		{
			Missions.SavePersistentState();
		}

		internal static void LoadPersistentState()
		{
			Missions.LoadPersistentState();
		}

		internal static void ResetRuntimeState()
		{
			Missions.ResetRuntimeState();
		}
	}

	[HarmonyPatch(typeof(PortDude), "OnTriggerEnter")]
	internal static class RegisteredLetterOfficeDeliveryBlockPatch
	{
		private static bool Prefix(Collider other)
		{
			Good good = other != null ? other.GetComponentInParent<Good>() : null;
			SaveablePrefab saveable =
				good != null ? good.GetComponent<SaveablePrefab>() : null;
			return !PostalMail.IsRegisteredLetter(saveable);
		}
	}

	// Mission Rework (nandbrew) delivers mission goods from the office page: its own patch on this
	// method records each mission good in a port's warehouse area, and its Deliver button calls
	// Good.Deliver on them. Registered and Anonymous Letters are delivered only at their own spots, so
	// they are taken back out of its record; it then shows a letter mission as having no goods there.
	// Its record: one list "portList" since 1.0.4, a list per port "portLists" in 1.0.3.
	[HarmonyPatch(typeof(IslandMarketWarehouseArea), "OnTriggerEnter")]
	internal static class MissionReworkLetterExclusionPatch
	{
		internal const string MissionReworkGuid = "com.nandbrew.missionrework";

		private const string RecordTypeName = "MissionRework.MissionPatches";
		private const string RecordFieldName = "portList";
		private const string PerPortRecordFieldName = "portLists";

		private static bool lookedUp;
		private static FieldInfo recordField;

		[HarmonyAfter(MissionReworkGuid)]
		private static void Postfix(Collider other, IslandMarket ___market)
		{
			Good good = other != null ? other.GetComponent<Good>() : null;
			if (good == null ||
				___market == null ||
				!PostalMail.IsRegisteredLetter(good.GetComponent<SaveablePrefab>()))
			{
				return;
			}

			object record = GetRecord();
			if (record is List<Good> goods)
			{
				goods.Remove(good);
			}
			else if (record is Dictionary<int, List<Good>> perPort &&
				perPort.TryGetValue(___market.GetPortIndex(), out List<Good> portGoods))
			{
				portGoods.Remove(good);
			}
		}

		// Looked up once, and only with Mission Rework loaded (AccessTools.TypeByName logs a HarmonyX
		// warning for a missing type). The value is read each time: Mission Rework creates its list late.
		private static object GetRecord()
		{
			if (!lookedUp)
			{
				lookedUp = true;
				if (BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(MissionReworkGuid))
				{
					Type type = AccessTools.TypeByName(RecordTypeName);
					// Plain reflection: AccessTools.Field also logs a warning for a missing field.
					const BindingFlags staticField =
						BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
					recordField = type == null
						? null
						: type.GetField(RecordFieldName, staticField) ??
							type.GetField(PerPortRecordFieldName, staticField);
					if (recordField == null)
					{
						Debug.LogWarning(
							"Postal Expansion: Mission Rework's warehouse goods list was not found; " +
							"its office button may deliver letters.");
					}
				}
			}

			return recordField?.GetValue(null);
		}
	}

	internal static class AnonymousLetterMissions
	{
		internal const int RequiredReputation = 8;
		internal const float DueDayBaseSpeed =
			RegisteredLetterMissions.DueDayBaseSpeed;
		internal const float ReputationMultiplier = 10f;
		internal const int FixedGoldReward = 5;
		internal const int OneDayLateGoldReward = 1;
		internal const int SeverelyLatePenalty = -8000;

		private static readonly LetterMissionSaveKeys SaveKeys =
			new LetterMissionSaveKeys(
				"PostalExpansion.AnonymousLetter.Active.v1",
				"PostalExpansion.AnonymousLetter.Claimed.v1");
		// Saves from before 0.5.13 hold Pirate Hideout under the Registered Letter keys.
		private static readonly LetterMissionSaveKeys LegacyPirateHideoutSaveKeys =
			new LetterMissionSaveKeys(
				"PostalExpansion.RegisteredLetter.Active.v1",
				"PostalExpansion.RegisteredLetter.Claimed.v1");

		private static readonly LetterMissionSet
			Missions = new LetterMissionSet(
				"Anonymous Letter",
				LetterMissionDefinitions.Anonymous,
				SaveKeys,
				RequiredReputation,
				DueDayBaseSpeed,
				FixedGoldReward,
				destination => "Anonymous letter");

		internal static void AddMissions(Port origin, List<Mission> missions)
		{
			Missions.AddMissions(origin, missions);
		}

		internal static int GetGoldReward(int daysLate)
		{
			if (daysLate <= 0)
			{
				return FixedGoldReward;
			}

			return daysLate == 1 ? OneDayLateGoldReward : 0;
		}

		internal static List<string> GetDebugStatusLines()
		{
			return Missions.GetDebugStatusLines();
		}

		internal static bool TryGetDefinition(
			Mission mission,
			out LetterMissionDefinition definition)
		{
			return Missions.TryGetDefinition(mission, out definition);
		}

		internal static void MissionAccepted(Mission mission)
		{
			Missions.MissionAccepted(mission);
		}

		internal static void MissionDelivered(Mission mission)
		{
			Missions.MissionDelivered(mission);
		}

		internal static void SavePersistentState()
		{
			Missions.SavePersistentState();
		}

		internal static void LoadPersistentState()
		{
			Missions.LoadPersistentState(LegacyPirateHideoutSaveKeys);
		}

		internal static void ResetRuntimeState()
		{
			Missions.ResetRuntimeState();
		}
	}

	[HarmonyPatch(typeof(ShipItem), nameof(ShipItem.UpdateLookText))]
	internal static class AnonymousLetterItemLookTextPatch
	{
		private static bool Prefix(ShipItem __instance)
		{
			if (__instance == null ||
				!PostalMail.IsRegisteredLetter(
					__instance.GetComponent<SaveablePrefab>()))
			{
				return true;
			}

			Good good = __instance.GetComponent<Good>();
			int missionIndex = good != null ? good.GetMissionIndex() : -1;
			if (missionIndex < 0 ||
				PlayerMissions.missions == null ||
				missionIndex >= PlayerMissions.missions.Length)
			{
				return true;
			}

			Mission mission = PlayerMissions.missions[missionIndex];
			if (!AnonymousLetterMissions.TryGetDefinition(mission, out _))
			{
				return true;
			}

			__instance.lookText = "due: " + mission.GetDueText();
			return false;
		}
	}
}
