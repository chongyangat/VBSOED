using UnityEngine;

public class PopulationSystemManager : MonoBehaviour
{
	[SerializeField]
	private GameObject planePrefab;

	[SerializeField]
	private GameObject circlePrefab;

	public GameObject pointPrefab;

	[HideInInspector]
	public bool isConcert;

	[HideInInspector]
	public bool isStreet;

	[HideInInspector]
	public Vector3 mousePos;

	public void Concert(Vector3 pos)
	{
		isConcert = false;
		GameObject gameObject = new GameObject();
		gameObject.transform.position = pos;
		gameObject.name = "Audience";
		gameObject.AddComponent<StandingPeopleConcert>();
		StandingPeopleConcert component = gameObject.GetComponent<StandingPeopleConcert>();
		component.planePrefab = planePrefab;
		component.circlePrefab = circlePrefab;
		component.SpawnRectangleSurface();
	}

	public void Street(Vector3 pos)
	{
		isStreet = false;
		GameObject gameObject = new GameObject();
		gameObject.transform.position = pos;
		gameObject.name = "Talking people";
		gameObject.AddComponent<StandingPeopleStreet>();
		StandingPeopleStreet component = gameObject.GetComponent<StandingPeopleStreet>();
		component.planePrefab = planePrefab;
		component.circlePrefab = circlePrefab;
		component.SpawnRectangleSurface();
	}
}
