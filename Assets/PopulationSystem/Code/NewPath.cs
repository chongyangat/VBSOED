using System.Collections.Generic;
#if UNITY_EDITOR
using UnityEditor;
# endif
using UnityEngine;

public class NewPath : MonoBehaviour
{
	private List<Vector3> points = new List<Vector3>();

	public int pointLenght;

	public Vector3 mousePos;

	public string pathName;

	public bool errors;

	public bool exit;

	public GameObject par;

	public List<Vector3> PointsGet()
	{
		return points;
	}

	public void PointSet(int index, Vector3 pos)
	{
		points.Add(pos);
		if (par == null)
		{
			par = new GameObject();
			par.name = "New path points";
			par.transform.parent = base.gameObject.transform;
		}
		GameObject pointPrefab = GameObject.Find("Population System").GetComponent<PopulationSystemManager>().pointPrefab;
		GameObject gameObject = Object.Instantiate((Object)pointPrefab, pos, Quaternion.identity) as GameObject;
		gameObject.name = "p" + index;
		gameObject.transform.parent = par.transform;
	}

	public void OnDrawGizmos()
	{
#if UNITY_EDITOR
        Selection.activeGameObject = base.gameObject;
		ActiveEditorTracker.sharedTracker.isLocked = true; 
#endif
		Gizmos.color = Color.green;
		if (pointLenght > 0 && !exit)
		{
			Gizmos.DrawLine(points[pointLenght - 1], mousePos);
		}
		if (pointLenght > 1)
		{
			for (int i = 0; i < pointLenght - 1; i++)
			{
				Gizmos.DrawLine(points[i], points[i + 1]);
			}
		}
	}
}
